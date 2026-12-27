using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

public sealed class TautulliIntegration(ServiceHttp http) : IWatchHistorySource
{
    /// <summary>Large on purpose: with a long history, Tautulli needs about as much time for a small page as for a big one.</summary>
    private const int PageSize = 25_000;

    public ServiceDefinition Definition { get; } = new("tautulli", "Tautulli", ServiceGroups.WatchHistory,
        "Detailed watch history: who watched what, when and for how long.", CredentialKind.ApiKey, 8181, "https://github.com/Tautulli/Tautulli/wiki",
        "/settings#tabs_tabs-web_interface", "Settings → Web Interface → API");

    public bool IsDetailed => true;

    public async Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var info = await CallAsync(service, "get_tautulli_info", "", ct);
        var version = info.Text("tautulli_version") ?? throw ServiceHttp.NotTheService(service);
        return new ServiceInfo($"Tautulli {version.TrimStart('v')}", await GetServerIdAsync(service, ct));
    }

    public async Task<PlayHistory> GetPlaysAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct)
    {
        // It leaves out people and libraries that were archived, unless asked. Without grouping, because a grouped play
        // only tells when someone last continued watching. What is playing right now isn't a play yet.
        var types = string.Join(',', kinds.Select(kind => kind == MediaKind.Movie ? "movie" : "episode"));
        var query = $"&grouping=0&include_activity=0&include_archived=1&media_type={types}&order_column=date&order_dir=asc&length={PageSize}";
        var rows = new Dictionary<long, JsonElement>();
        for (var start = 0; ;)
        {
            var page = await CallAsync(service, "get_history", $"{query}&start={start}", ct);
            var found = page.Get("data").List(service, "list of plays");
            if (page.Int("recordsFiltered") is not { } total) throw ServiceHttp.Unexpected(service, "number of plays");
            foreach (var row in found) rows[row.Id("row_id") ?? row.Id("id") ?? throw ServiceHttp.Unexpected(service, "ids of the plays")] = row;

            start += found.Count;
            if (found.Count > 0 && start < total) continue;
            if (rows.Count < total) throw ServiceHttp.Incomplete(service, "plays", rows.Count, total);
            return new PlayHistory(await GetServerIdAsync(service, ct), rows.Select(row => Parse(row.Key, row.Value)).OfType<PlayEntry>().Where(play => kinds.Contains(play.Kind)).ToList());
        }
    }

    internal static PlayEntry? Parse(long id, JsonElement row)
    {
        MediaKind? kind = row.Text("media_type") switch { "movie" => MediaKind.Movie, "episode" => MediaKind.Series, _ => null };
        var watchedAt = row.UnixDate("stopped") ?? row.UnixDate("started") ?? row.UnixDate("date");
        if (kind is null || watchedAt is null || row.Bool("live") == true) return null;

        var isEpisode = kind == MediaKind.Series;
        return new PlayEntry(id, kind.Value, row.Text(isEpisode ? "grandparent_title" : "title") ?? "Unknown", watchedAt.Value)
        {
            RatingKey = row.Text(isEpisode ? "grandparent_rating_key" : "rating_key"),
            Year = isEpisode ? null : row.Id("year"), // For an episode this is the year of the episode, not of the series.
            SeasonNumber = isEpisode ? row.Int("parent_media_index") : null,
            EpisodeNumber = isEpisode ? row.Int("media_index") : null,
            EpisodeTitle = isEpisode ? row.Text("title") : null,
            StartedAt = row.UnixDate("started"),
            GroupId = row.Id("reference_id"),
            UserName = row.Text("friendly_name") ?? row.Text("user") ?? "Unknown",
            AccountId = row.Long("user_id") is > 0 and var account ? account : null,
            AccountName = row.Text("user"),
            DurationSeconds = Math.Max(0, row.Int("play_duration") ?? row.Int("duration") ?? 0),
            PercentComplete = Math.Clamp(row.Int("percent_complete") ?? 0, 0, 100),
            Completed = row.Number("watched_status") >= 1
        };
    }

    private async Task<string?> GetServerIdAsync(ServiceEndpoint service, CancellationToken ct) => (await CallAsync(service, "get_server_info", "", ct)).Text("pms_identifier");

    private async Task<JsonElement> CallAsync(ServiceEndpoint service, string command, string arguments, CancellationToken ct)
    {
        JsonElement answer;
        try
        {
            answer = await http.GetJsonAsync(service, $"/api/v2?apikey={Uri.EscapeDataString(service.ApiKey ?? "")}&cmd={command}{arguments}", ct);
        }
        catch (ServiceException ex) when (ex.Problem == ServiceProblem.WrongAddress)
        {
            throw new ServiceException(ex.Problem, $"{ex.Message} If the address is correct, enable the API in {service.Name}: Settings → Web Interface → Enable API.", ex);
        }

        var response = answer.Get("response") ?? throw ServiceHttp.NotTheService(service);
        if (response.Text("result") != "success") throw new ServiceException(ServiceProblem.BadAnswer, $"{service.Name} returned an error: {ServiceHttp.Hide(service, response.Text("message")) ?? "no reason given"}.");
        return response.Get("data") ?? throw ServiceHttp.Unexpected(service, "data");
    }
}
