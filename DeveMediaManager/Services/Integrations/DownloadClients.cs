using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeveMediaManager.Services.Integrations;

public sealed class QBittorrentIntegration(ServiceHttp http, RefusedLogins refusedLogins) : ITorrentSource
{
    public ServiceDefinition Definition { get; } = new("qbittorrent", "qBittorrent", ServiceGroups.Downloads,
        "Your torrents per tracker, with their size, ratio and seeding time.", CredentialKind.LoginOrApiKey, 8080, "https://github.com/qbittorrent/qBittorrent/wiki",
        KeyHelp: "Tools → Options → Web UI. Needs qBittorrent 5.2 or newer.");

    public async Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        using var response = await GetAsync(service, "/api/v2/app/version", ct);
        var version = (await response.Content.ReadAsStringAsync(ct)).Trim();
        if (!version.StartsWith('v') || version.Length > 20) throw ServiceHttp.NotTheService(service);
        return new ServiceInfo($"qBittorrent {version[1..]}");
    }

    public async Task<IReadOnlyList<DownloadEntry>> GetDownloadsAsync(ServiceEndpoint service, CancellationToken ct) =>
        ((JsonElement?)await GetJsonAsync(service, "/api/v2/torrents/info", ct)).List(service, "list of torrents").Select(Parse).ToList();

    public async Task<IReadOnlyList<TorrentFile>?> GetFilesAsync(ServiceEndpoint service, DownloadEntry torrent, CancellationToken ct)
    {
        var hash = Uri.EscapeDataString(torrent.ExternalId);
        var answer = ((JsonElement?)await GetJsonAsync(service, $"/api/v2/torrents/files?hash={hash}", ct)).List(service, "list of files").ToList();
        var files = answer.Select(file => new TorrentFile(file.Text("name") ?? throw ServiceHttp.Unexpected(service, "names of the files"), file.Long("size"), file.Int("priority") != 0)).ToList();
        var sum = files.Sum(file => file.SizeBytes);
        if (torrent.SizeBytes <= 0 || sum == torrent.SizeBytes || sum == torrent.TotalBytes) return files; // Without a size, it still has to find out what is in it.
        // Some torrents have empty space between the files, which only the total counts. Then the pieces have to tell it.
        return HasAllPieces(answer, (await GetJsonAsync(service, $"/api/v2/torrents/properties?hash={hash}", ct)).Long("pieces_num")) ? files : null;
    }

    /// <summary>Whether the files follow each other from the first to the last piece. One that is missing leaves a gap, unless it is smaller than a piece, and no movie or episode is.</summary>
    internal static bool HasAllPieces(IEnumerable<JsonElement> files, long pieces)
    {
        var next = 0L;
        foreach (var file in files.Where(file => file.Long("size") > 0).OrderBy(file => file.Long("index")))
        {
            // A file can start in the piece that the one before it ends in.
            if (file.Get("piece_range").Items().ToList() is not [{ ValueKind: JsonValueKind.Number } from, { ValueKind: JsonValueKind.Number } to] || (from.GetInt64() != next && from.GetInt64() != next - 1)) return false;
            next = to.GetInt64() + 1;
        }

        return pieces > 0 && next == pieces;
    }

    public async Task<DownloadFolders> GetFoldersAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var settings = await GetJsonAsync(service, "/api/v2/app/preferences", ct);
        var categories = await GetJsonAsync(service, "/api/v2/torrents/categories", ct);
        if (settings.Text("save_path") is not { } main || categories.ValueKind != JsonValueKind.Object) throw ServiceHttp.Unexpected(service, "folders");
        return new DownloadFolders([main], categories.EnumerateObject().Select(category => category.Value.Text("savePath") ?? $"{main.TrimEnd('/', '\\')}/{category.Name}").Distinct().ToList(),
            new[] { settings.Text("temp_path"), settings.Text("export_dir"), settings.Text("export_dir_fin") }.OfType<string>().Concat(settings.Get("scan_dirs") is { ValueKind: JsonValueKind.Object } watched ? watched.EnumerateObject().Select(folder => folder.Name) : []).ToList());
    }

    public async Task RemoveAsync(ServiceEndpoint service, string hash, bool withFiles, CancellationToken ct)
    {
        using var response = await SendAsync(service, HttpMethod.Post, "/api/v2/torrents/delete", ct, new FormUrlEncodedContent([new("hashes", hash), new("deleteFiles", withFiles ? "true" : "false")]));
    }

    public async Task<bool> UsesRecycleBinAsync(ServiceEndpoint service, CancellationToken ct) =>
        (await GetJsonAsync(service, "/api/v2/app/preferences", ct)).Text("torrent_content_remove_option") == "MoveToTrash";

    private async Task<JsonElement> GetJsonAsync(ServiceEndpoint service, string path, CancellationToken ct)
    {
        using var response = await GetAsync(service, path, ct);
        try
        {
            return await JsonSerializer.DeserializeAsync<JsonElement>(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException ex)
        {
            throw ServiceHttp.NotTheService(service, ex);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new ServiceException(ServiceProblem.Unreachable, $"{service.Name} stopped halfway through its answer.", ex);
        }
    }

    internal static DownloadEntry Parse(JsonElement torrent)
    {
        var isDone = torrent.Number("progress") >= 1;
        var ratio = torrent.Number("ratio");
        return new DownloadEntry(torrent.Text("hash") ?? "", torrent.Text("name") ?? "Unknown", torrent.Long("size"), State(torrent.Text("state") ?? "", isDone))
        {
            Source = TrackerHost(torrent),
            Category = torrent.Text("category"),
            Folder = torrent.Text("content_path") ?? torrent.Text("save_path"),
            SavePath = torrent.Text("save_path"),
            TotalBytes = torrent.Get("total_size") is null ? null : torrent.Long("total_size"),
            DownloadId = torrent.Text("hash")?.ToUpperInvariant(),
            AddedAt = torrent.UnixDate("added_on"),
            FinishedAt = isDone ? torrent.UnixDate("completion_on") : null,
            Ratio = ratio is null or < 0 ? null : ratio, // -1 stands for infinite. Not rounded, because a tracker doesn't do that either.
            UploadedBytes = torrent.Long("uploaded"),
            SeedingSeconds = torrent.Long("seeding_time"),
            Percent = (int)Math.Floor((torrent.Number("progress") ?? 0) * 100)
        };
    }

    /// <summary>Only the host: the rest of the address is often the personal key of the user.</summary>
    private static string? TrackerHost(JsonElement torrent)
    {
        // "tracker" is the one that works right now, and empty when none does. The magnet link always lists them all.
        var address = torrent.Text("tracker") ?? torrent.Text("magnet_uri")?.Split('&').Where(part => part.StartsWith("tr=", StringComparison.Ordinal)).Select(part => Uri.UnescapeDataString(part[3..])).FirstOrDefault();
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;
    }

    private static DownloadState State(string state, bool isDone) => state switch
    {
        "error" or "missingFiles" => DownloadState.Failed,
        "pausedUP" or "stoppedUP" => DownloadState.Finished,
        "pausedDL" or "stoppedDL" => DownloadState.Paused,
        _ => isDone ? DownloadState.Seeding : DownloadState.Downloading
    };

    private Task<HttpResponseMessage> GetAsync(ServiceEndpoint service, string path, CancellationToken ct) => SendAsync(service, HttpMethod.Get, path, ct);

    private async Task<HttpResponseMessage> SendAsync(ServiceEndpoint service, HttpMethod method, string path, CancellationToken ct, HttpContent? content = null)
    {
        var cookies = service.ApiKey is null ? await LoginAsync(service, ct) : null;
        using var request = new HttpRequestMessage(method, ServiceHttp.BuildUri(service, path)) { Content = content };
        request.Headers.Referrer = new Uri(service.Url);
        if (service.ApiKey is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", service.ApiKey);
        else if (cookies!.Length > 0) request.Headers.Add("Cookie", cookies);
        try
        {
            return await http.SendAsync(service, request, ct);
        }
        catch (ServiceException ex) when (ex.Problem == ServiceProblem.Refused && service.ApiKey is null)
        {
            throw new ServiceException(ex.Problem, $"{service.Name} accepted the login, but its Web UI security blocks this app. Check the options under Tools → Options → Web UI → Security.", ex);
        }
    }

    /// <summary>Returns the session cookie. It is empty when qBittorrent lets this address in without a login.</summary>
    private async Task<string> LoginAsync(ServiceEndpoint service, CancellationToken ct)
    {
        // It blocks an address for an hour after five wrong passwords. Behind that address can be more than this app, so only
        // the user may try the same password again.
        if (!service.IsTriedByUser && refusedLogins.Find(service) is { } earlier) throw new ServiceException(ServiceProblem.Refused, earlier);

        using var request = new HttpRequestMessage(HttpMethod.Post, ServiceHttp.BuildUri(service, "/api/v2/auth/login"));
        request.Headers.Referrer = new Uri(service.Url); // Its protection against cross-site requests requires this.
        request.Content = new FormUrlEncodedContent([new("username", service.Username ?? ""), new("password", service.Password ?? "")]);
        // It gives the same answer when the port of the address isn't its own port, which happens easily with Docker.
        var refused = $"{service.Name} did not accept the username and password. If you are sure they are right: it also says this when the port in the address is not the one under Tools → Options → Web UI.";
        try
        {
            using var response = await http.SendAsync(service, request, ct);
            // Before version 5.2 a wrong password is not an error.
            if ((await response.Content.ReadAsStringAsync(ct)).StartsWith("Fails", StringComparison.Ordinal)) throw new ServiceException(ServiceProblem.Refused, refused);
            refusedLogins.Remove(service);
            return response.Headers.TryGetValues("Set-Cookie", out var cookies) ? string.Join("; ", cookies.Select(cookie => cookie.Split(';')[0])) : "";
        }
        catch (ServiceException ex) when (ex.Problem == ServiceProblem.Refused)
        {
            var isBlocked = ex.Answer?.Contains("banned", StringComparison.OrdinalIgnoreCase) == true;
            var message = isBlocked ? $"{service.Name} blocks this app for a while, because of too many failed logins. Wait an hour, or restart {service.Name}, and then test again." : refused;
            refusedLogins.Add(service, message);
            throw new ServiceException(ex.Problem, message, ex);
        }
    }
}

public sealed partial class NzbGetIntegration(ServiceHttp http) : IDownloadSource
{
    public ServiceDefinition Definition { get; } = new("nzbget", "NZBGet", ServiceGroups.Downloads,
        "Your Usenet downloads, with what failed and where they ended up.", CredentialKind.Login, 6789, "https://nzbget.com/documentation/");

    public async Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct) =>
        new($"NZBGet {(await CallAsync(service, "version", ct)).GetString()}");

    public async Task<IReadOnlyList<DownloadEntry>> GetDownloadsAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var queue = ((JsonElement?)await CallAsync(service, "listgroups", ct)).List(service, "queue").Select(ParseQueued);
        var history = ((JsonElement?)await CallAsync(service, "history", ct)).List(service, "history")
            .Select(item => item.Text("Status") is null ? throw ServiceHttp.Unexpected(service, "status of its downloads") : ParseFinished(item));
        return [.. queue, .. history];
    }

    public async Task<DownloadFolders> GetFoldersAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var settings = ((JsonElement?)await CallAsync(service, "config", ct)).List(service, "settings").Where(option => option.Text("Name") is not null)
            .GroupBy(option => option.Text("Name")!, StringComparer.OrdinalIgnoreCase).ToDictionary(option => option.Key, option => option.First().Text("Value"), StringComparer.OrdinalIgnoreCase);
        return ParseFolders(settings) ?? throw ServiceHttp.Unexpected(service, "folders");
    }

    /// <summary>The settings can refer to each other, as in ${MainDir}/completed.</summary>
    internal static DownloadFolders? ParseFolders(IReadOnlyDictionary<string, string?> settings)
    {
        string? Read(string name, int depth = 0) => settings.GetValueOrDefault(name) is not { } value ? null
            : Reference().Replace(value, match => depth > 5 ? "" : Read(match.Groups[1].Value, depth + 1) ?? "");

        if (Read("DestDir") is not { } main) return null;
        var categories = new List<string>();
        for (var i = 1; Read($"Category{i}.Name") is { } name; i++)
        {
            if (Read($"Category{i}.DestDir") is { } own) categories.Add(own);
            else if (!string.Equals(Read("AppendCategoryDir"), "no", StringComparison.OrdinalIgnoreCase)) categories.Add($"{main.TrimEnd('/', '\\')}/{name}");
        }

        return new DownloadFolders([main], categories, new[] { "InterDir", "NzbDir", "QueueDir", "TempDir", "ScriptDir", "WebDir" }.Select(name => Read(name)).OfType<string>().ToList());
    }

    [GeneratedRegex(@"\$\{(\w+)\}")]
    private static partial Regex Reference();

    /// <summary>Radarr and Sonarr give everything they send a number of their own.</summary>
    private static string? DownloadId(JsonElement item) =>
        item.Get("Parameters").Items().FirstOrDefault(parameter => parameter.Text("Name") == "drone") is { ValueKind: JsonValueKind.Object } own ? own.Text("Value")?.ToUpperInvariant() : null;

    internal static DownloadEntry ParseQueued(JsonElement group)
    {
        var (size, remaining) = (Size(group, "FileSize"), Size(group, "RemainingSize"));
        return new DownloadEntry(group.Text("NZBID") ?? "", group.Text("NZBName") ?? "Unknown", size, group.Text("Status") == "PAUSED" ? DownloadState.Paused : DownloadState.Downloading)
        {
            Category = group.Text("Category"),
            Folder = group.Text("DestDir"),
            DownloadId = DownloadId(group),
            Percent = size == 0 ? 0 : (int)Math.Clamp((size - remaining) * 100 / size, 0, 100)
        };
    }

    internal static DownloadEntry ParseFinished(JsonElement item)
    {
        // For example SUCCESS/ALL, FAILURE/HEALTH or DELETED/MANUAL. With a warning, the files are there all the same. So they
        // are with something else that isn't known here, and what failed can be removed by itself.
        var state = item.Text("Status")?.Split('/')[0] switch { "FAILURE" => DownloadState.Failed, "DELETED" => DownloadState.Removed, _ => DownloadState.Finished };
        return new DownloadEntry(item.Text("NZBID") ?? "", item.Text("Name") ?? "Unknown", Size(item, "FileSize"), state)
        {
            Category = item.Text("Category"),
            Folder = item.Text("FinalDir") ?? item.Text("DestDir"),
            DownloadId = DownloadId(item),
            FinishedAt = item.UnixDate("HistoryTime"),
            Detail = item.Text("Status"),
            Percent = state == DownloadState.Finished ? 100 : 0
        };
    }

    /// <summary>Sizes are sent as two halves of 32 bits each.</summary>
    private static long Size(JsonElement item, string name) => (item.Long(name + "Hi") << 32) + item.Long(name + "Lo");

    private async Task<JsonElement> CallAsync(ServiceEndpoint service, string method, CancellationToken ct)
    {
        var login = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{service.Username}:{service.Password}"));
        var answer = await http.GetJsonAsync(service, $"/jsonrpc/{method}", ct, headers => headers.Authorization = new AuthenticationHeaderValue("Basic", login));
        return answer.Get("result") ?? throw ServiceHttp.NotTheService(service);
    }
}
