using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeveMediaManager.Data;
using DeveMediaManager.Removal;

namespace DeveMediaManager.Services.Integrations;

/// <summary>What Sonarr and Radarr have in common: they share most of their API.</summary>
public abstract class ServarrIntegration(ServiceHttp http) : ILibrarySource
{
    private const int PageSize = 500;

    /// <summary>The number of "a download was imported" in the history of both.</summary>
    private const int ImportedEvent = 3;

    public abstract ServiceDefinition Definition { get; }
    public abstract MediaKind Kind { get; }

    public abstract Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct);
    public abstract Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, int externalId, CancellationToken ct);

    public async Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var status = await GetAsync(service, "/api/v3/system/status", ct);
        var app = status.Text("appName") ?? throw ServiceHttp.NotTheService(service);
        if (!app.Equals(Definition.Name, StringComparison.OrdinalIgnoreCase)) throw new ServiceException(ServiceProblem.WrongAddress, $"This is the address of {app}, not of {Definition.Name}.");
        return new ServiceInfo($"{app} {status.Text("version")}");
    }

    public Task<HttpResponseMessage> GetPosterAsync(ServiceEndpoint service, MediaItem item, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ServiceHttp.BuildUri(service, $"/api/v3/mediacover/{item.ExternalId}/poster-500.jpg"));
        request.Headers.Add("X-Api-Key", service.ApiKey);
        return http.SendAsync(service, request, ct);
    }

    protected abstract string Resource { get; }

    /// <summary>What its history calls the number of what was imported.</summary>
    protected abstract string ImportedItem { get; }

    public async Task<TitleDetails?> FindTitleAsync(ServiceEndpoint service, MediaKind kind, int externalId, CancellationToken ct)
    {
        JsonElement title;
        try
        {
            title = await GetAsync(service, $"/api/v3/{Resource}/{externalId}", ct);
        }
        catch (ServiceException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            await TestAsync(service, ct); // With a wrong address nothing is found either, and that says nothing about the title.
            return null;
        }

        if (title.Int("id") != externalId) throw ServiceHttp.Unexpected(service, "title");
        var settings = await GetAsync(service, "/api/v3/config/mediamanagement", ct);
        return new TitleDetails(title.Text("title") ?? "Unknown", title.Id("tmdbId"), title.Id("tvdbId"), await GetFilesAsync(service, externalId, ct),
            title.Text("path") ?? throw ServiceHttp.Unexpected(service, "folder of a title"), settings.Text("recycleBin") is { Length: > 0 } bin ? new RecycleBin(bin, settings.Int("recycleBinCleanupDays") ?? 0) : null);
    }

    /// <summary>The option that keeps its import lists from adding a removed title again. Someone who asks for it still gets it.</summary>
    protected abstract string ExcludeOption { get; }

    public async Task RemoveTitleAsync(ServiceEndpoint service, MediaKind kind, int externalId, CancellationToken ct)
    {
        await CheckFolderAsync(service, externalId, ct);
        await ChangeAsync(service, HttpMethod.Delete, $"/api/v3/{Resource}/{externalId}?deleteFiles=true&{ExcludeOption}=true", ct);
    }

    /// <summary>
    /// When its folder isn't there, e.g. because a disk isn't connected, it says that removing went well and forgets the
    /// title, while the files are still on that disk.
    /// </summary>
    protected async Task CheckFolderAsync(ServiceEndpoint service, int externalId, CancellationToken ct)
    {
        var path = (await GetAsync(service, $"/api/v3/{Resource}/{externalId}", ct)).Text("path") ?? "";
        foreach (var folder in await GetListAsync(service, "/api/v3/rootfolder", "list of folders", ct))
        {
            var root = (folder.Text("path") ?? "").TrimEnd('/', '\\');
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && path[root.Length..] is ['/' or '\\', ..] && folder.Get("accessible")?.ValueKind == JsonValueKind.False)
                throw new ServiceException(ServiceProblem.BadAnswer, $"{service.Name} can't reach its folder {root} right now, so nothing was removed. Is that disk connected?");
        }
    }

    public abstract Task<IReadOnlyList<string>> RemoveSeasonsAsync(ServiceEndpoint service, int externalId, IReadOnlySet<int> seasons, CancellationToken ct);
    protected abstract Task<IReadOnlyList<TitleFile>> GetFilesAsync(ServiceEndpoint service, int externalId, CancellationToken ct);

    public async Task<IReadOnlyList<ImportEntry>> GetImportsAsync(ServiceEndpoint service, Func<long, DateTime, bool> isKnown, CancellationToken ct)
    {
        var imports = new Dictionary<long, ImportEntry>();
        for (var page = 1; ; page++)
        {
            var answer = await GetAsync(service, $"/api/v3/history?page={page}&pageSize={PageSize}&sortKey=date&sortDirection=descending&eventType={ImportedEvent}", ct);
            var rows = answer.Get("records").List(service, "history");
            foreach (var row in rows)
            {
                var id = row.Long("id");
                if (id == 0) throw ServiceHttp.Unexpected(service, "ids of the history");
                var at = row.Date("date") ?? DateTime.UnixEpoch;
                if (isKnown(id, at)) return imports.Values.ToList();
                var data = row.Get("data") ?? default;
                imports[id] = new ImportEntry(id, row.Text("downloadId")?.ToUpperInvariant(), row.Text("sourceTitle"), data.Text("droppedPath"), row.Int(ImportedItem) is > 0 and var item ? item : null, at);
            }

            if (rows.Count < PageSize) return imports.Values.ToList();
        }
    }

    public async Task<IReadOnlyList<QueueEntry>> GetQueueAsync(ServiceEndpoint service, CancellationToken ct) => (await GetQueueRowsAsync(service, ct)).Select(ParseQueued).ToList();

    protected async Task<List<JsonElement>> GetQueueRowsAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var all = new List<JsonElement>();
        for (var page = 1; ; page++)
        {
            var answer = await GetAsync(service, $"/api/v3/queue?page={page}&pageSize={PageSize}&includeUnknownMovieItems=true&includeUnknownSeriesItems=true", ct);
            var rows = answer.Get("records").List(service, "queue");
            all.AddRange(rows);
            if (rows.Count < PageSize) return all;
        }
    }

    internal static QueueEntry ParseQueued(JsonElement row)
    {
        var messages = row.Get("statusMessages").Items().SelectMany(message => message.Texts("messages")).Prepend(row.Text("errorMessage")).OfType<string>().Distinct().ToList();
        // Importing or waiting for its turn is no problem, and neither is a tracker that doesn't answer.
        var isStuck = row.Text("trackedDownloadState") is "importBlocked" or "failedPending" or "failed" || (row.Text("trackedDownloadState") == "importPending" && row.Text("trackedDownloadStatus") is "warning" or "error");
        return new QueueEntry(row.Int("id") ?? 0, row.Text("downloadId")?.ToUpperInvariant(), row.Text("title") ?? "Unknown", row.Text("outputPath"), isStuck ? messages.Count > 0 ? string.Join(" ", messages.Take(3)) : "It can't be imported." : null);
    }

    public Task RejectDownloadAsync(ServiceEndpoint service, int queueId, CancellationToken ct) =>
        ChangeAsync(service, HttpMethod.Delete, $"/api/v3/queue/{queueId}?removeFromClient=true&blocklist=true&skipRedownload=false", ct);

    protected Task ChangeAsync(ServiceEndpoint service, HttpMethod method, string path, CancellationToken ct, HttpContent? content = null) =>
        http.ChangeAsync(service, method, path, ct, headers => headers.Add("X-Api-Key", service.ApiKey), content);

    protected Task<JsonElement> GetAsync(ServiceEndpoint service, string path, CancellationToken ct) =>
        http.GetJsonAsync(service, path, ct, headers => headers.Add("X-Api-Key", service.ApiKey));

    protected async Task<IReadOnlyList<JsonElement>> GetListAsync(ServiceEndpoint service, string path, string what, CancellationToken ct)
    {
        var items = ((JsonElement?)await GetAsync(service, path, ct)).List(service, what);
        return items.All(item => item.Id("id") is not null) ? items : throw ServiceHttp.Unexpected(service, what);
    }

    protected async Task<Dictionary<int, string>> GetTagsAsync(ServiceEndpoint service, CancellationToken ct) =>
        (await GetListAsync(service, "/api/v3/tag", "list of tags", ct)).ToDictionary(tag => tag.Int("id")!.Value, tag => tag.Text("label") ?? "?");

    protected static List<string> Tags(JsonElement item, Dictionary<int, string> tags) =>
        item.Get("tags").Items().Select(id => id.ValueKind == JsonValueKind.Number ? tags.GetValueOrDefault(id.GetInt32()) : null).OfType<string>().Order().ToList();

    /// <summary>The address of the poster ends with a code that changes with the picture.</summary>
    protected static string? PosterVersion(JsonElement item) =>
        item.Get("images").Items().FirstOrDefault(image => image.Text("coverType") == "poster") is { ValueKind: JsonValueKind.Object } poster && poster.Text("url") is { } url
            ? url[(url.IndexOf('?') + 1)..]
            : null;

    protected static (string? Quality, int? Resolution, string? Codec, List<string> Languages) FileDetails(JsonElement file)
    {
        var quality = file.Get("quality")?.Get("quality") ?? default;
        var media = file.Get("mediaInfo") ?? default;
        return (quality.Text("name"), MediaNames.Resolution(media.Text("resolution")) ?? (quality.Int("resolution") is > 0 and var lines ? lines : null), MediaNames.Codec(media.Text("videoCodec")),
            file.Get("languages").Items().Select(language => language.Text("name")).OfType<string>().Where(name => name != "Unknown").Distinct().ToList());
    }
}

public sealed class RadarrIntegration(ServiceHttp http) : ServarrIntegration(http)
{
    public override ServiceDefinition Definition { get; } = new("radarr", "Radarr", ServiceGroups.Library,
        "Your movies: which ones you have, how big they are and what quality they are in.", CredentialKind.ApiKey, 7878, "https://wiki.servarr.com/radarr",
        "/settings/general", "Settings → General → API Key");

    public override MediaKind Kind => MediaKind.Movie;
    protected override string Resource => "movie";
    protected override string ImportedItem => "movieId";

    public override async Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var tags = await GetTagsAsync(service, ct);
        return (await GetListAsync(service, "/api/v3/movie", "list of movies", ct)).Select(movie => Parse(movie, tags)).ToList();
    }

    public override Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, int externalId, CancellationToken ct) => throw new NotSupportedException("Movies have no episodes.");

    protected override string ExcludeOption => "addImportExclusion";

    public override Task<IReadOnlyList<string>> RemoveSeasonsAsync(ServiceEndpoint service, int externalId, IReadOnlySet<int> seasons, CancellationToken ct) => throw new NotSupportedException("Movies have no seasons.");

    protected override async Task<IReadOnlyList<TitleFile>> GetFilesAsync(ServiceEndpoint service, int externalId, CancellationToken ct) =>
        (await GetListAsync(service, $"/api/v3/moviefile?movieId={externalId}", "list of files", ct)).Select(file => new TitleFile(file.Text("path") ?? "", file.Long("size"), AddedAt: file.Date("dateAdded"))).ToList();

    internal static LibraryEntry Parse(JsonElement movie, Dictionary<int, string> tags)
    {
        var file = movie.Get("movieFile") ?? default;
        var (quality, resolution, codec, languages) = FileDetails(file);
        var title = movie.Text("title") ?? "Unknown";
        return new LibraryEntry(movie.Int("id")!.Value, title, movie.Text("sortTitle") ?? title)
        {
            Year = movie.Id("year"),
            TmdbId = movie.Id("tmdbId"),
            ImdbId = movie.Text("imdbId"),
            Path = movie.Text("path"),
            FileKey = MediaNames.FileKey(file.Text("path")),
            Quality = quality,
            Status = movie.Text("status"),
            SizeBytes = movie.Long("sizeOnDisk"),
            AddedAt = file.Date("dateAdded") ?? movie.Date("added"),
            Monitored = movie.Bool("monitored"),
            Genres = movie.Texts("genres"),
            Tags = Tags(movie, tags),
            Languages = languages,
            Rating = Rating(movie.Get("ratings") ?? default),
            RuntimeMinutes = movie.Id("runtime"),
            Certification = movie.Text("certification"),
            Studio = movie.Text("studio"),
            Resolution = resolution,
            VideoCodec = codec,
            PosterVersion = PosterVersion(movie)
        };
    }

    /// <summary>IMDb when it knows the movie, otherwise TMDB. Both go from 0 to 10, and 0 means that nobody voted.</summary>
    private static double? Rating(JsonElement ratings) =>
        new[] { "imdb", "tmdb" }.Select(source => ratings.Get(source)?.Number("value")).FirstOrDefault(value => value > 0) is { } rating ? Math.Round(rating, 1) : null;
}

public sealed class SonarrIntegration(ServiceHttp http) : ServarrIntegration(http)
{
    public override ServiceDefinition Definition { get; } = new("sonarr", "Sonarr", ServiceGroups.Library,
        "Your series: which seasons and episodes you have and how much space each season takes.", CredentialKind.ApiKey, 8989, "https://wiki.servarr.com/sonarr",
        "/settings/general", "Settings → General → API Key");

    public override MediaKind Kind => MediaKind.Series;
    protected override string Resource => "series";
    protected override string ImportedItem => "episodeId";

    public override async Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var tags = await GetTagsAsync(service, ct);
        return (await GetListAsync(service, "/api/v3/series", "list of series", ct)).Select(show => Parse(show, tags)).ToList();
    }

    public override async Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, int externalId, CancellationToken ct)
    {
        var files = await GetListAsync(service, $"/api/v3/episodefile?seriesId={externalId}", "list of files", ct);
        var episodes = await GetListAsync(service, $"/api/v3/episode?seriesId={externalId}", "list of episodes", ct);
        return ParseEpisodes(episodes, files);
    }

    protected override string ExcludeOption => "addImportListExclusion";

    /// <summary>
    /// Stops looking for the seasons first: otherwise it could start downloading them again while the files go. A download
    /// that still waits to be imported would put the files right back, also when nobody looks for the season anymore.
    /// </summary>
    public override async Task<IReadOnlyList<string>> RemoveSeasonsAsync(ServiceEndpoint service, int externalId, IReadOnlySet<int> seasons, CancellationToken ct)
    {
        await CheckFolderAsync(service, externalId, ct);
        var downloads = (await GetQueueRowsAsync(service, ct)).Where(row => row.Int("seriesId") == externalId).GroupBy(row => row.Text("downloadId") ?? row.Id("id")?.ToString(CultureInfo.InvariantCulture))
            .Where(rows => rows.Any(row => row.Int("seasonNumber") is not { } season || seasons.Contains(season))).ToList();
        if (downloads.FirstOrDefault(rows => rows.Any(row => row.Int("seasonNumber") is not { } season || !seasons.Contains(season))) is { } mixed)
            throw new RemovalException($"{service.Name} is still busy with the download \"{mixed.First().Text("title")}\", which has other seasons in it as well. Try again when that is done.");

        var show = JsonNode.Parse((await GetAsync(service, $"/api/v3/series/{externalId}", ct)).GetRawText())!.AsObject();
        if (show["seasons"] is not JsonArray list) throw ServiceHttp.Unexpected(service, "list of seasons");
        foreach (var season in list.OfType<JsonObject>().Where(season => seasons.Contains((int?)season["seasonNumber"] ?? -1))) season["monitored"] = false;
        await ChangeAsync(service, HttpMethod.Put, $"/api/v3/series/{externalId}", ct, JsonContent.Create(show));
        // One row stands for all of its download. What the download client has stays there, and shows up on the pages for that.
        foreach (var rows in downloads) await ChangeAsync(service, HttpMethod.Delete, $"/api/v3/queue/{rows.First().Int("id")}?removeFromClient=false&blocklist=false&skipRedownload=true", ct);

        var files = (await GetListAsync(service, $"/api/v3/episodefile?seriesId={externalId}", "list of files", ct)).Where(file => seasons.Contains(file.Int("seasonNumber") ?? -1)).Select(file => file.Int("id")!.Value).ToList();
        if (files.Count > 0) await ChangeAsync(service, HttpMethod.Delete, "/api/v3/episodefile/bulk", ct, JsonContent.Create(new { episodeFileIds = files }));
        return downloads.Select(rows => rows.First().Text("title") ?? "Unknown").ToList();
    }

    protected override async Task<IReadOnlyList<TitleFile>> GetFilesAsync(ServiceEndpoint service, int externalId, CancellationToken ct) =>
        (await GetListAsync(service, $"/api/v3/episodefile?seriesId={externalId}", "list of files", ct)).Select(file => new TitleFile(file.Text("path") ?? "", file.Long("size"), file.Int("seasonNumber"), file.Date("dateAdded"))).ToList();

    internal static LibraryEntry Parse(JsonElement show, Dictionary<int, string> tags)
    {
        var title = show.Text("title") ?? "Unknown";
        return new LibraryEntry(show.Int("id")!.Value, title, show.Text("sortTitle") ?? title)
        {
            Year = show.Id("year"),
            TmdbId = show.Id("tmdbId"),
            TvdbId = show.Id("tvdbId"),
            ImdbId = show.Text("imdbId"),
            Path = show.Text("path"),
            Status = show.Text("status"),
            SizeBytes = show.Get("statistics")?.Long("sizeOnDisk") ?? 0,
            AddedAt = show.Date("added"),
            Monitored = show.Bool("monitored"),
            Genres = show.Texts("genres"),
            Tags = Tags(show, tags),
            Rating = show.Get("ratings")?.Number("value") is > 0 and var rating ? Math.Round(rating, 1) : null,
            RuntimeMinutes = show.Id("runtime"),
            Certification = show.Text("certification"),
            Studio = show.Text("network"),
            PosterVersion = PosterVersion(show),
            Seasons = show.Get("seasons").Items().Select(season =>
            {
                var numbers = season.Get("statistics") ?? default;
                return new LibrarySeason(season.Int("seasonNumber") ?? 0, numbers.Long("sizeOnDisk"), numbers.Int("totalEpisodeCount") ?? 0, numbers.Int("episodeFileCount") ?? 0);
            }).ToList()
        };
    }

    /// <summary>One file can have more than one episode, so the files and the episodes are different lists.</summary>
    internal static IReadOnlyList<EpisodeFile> ParseEpisodes(IReadOnlyList<JsonElement> episodes, IReadOnlyList<JsonElement> files)
    {
        var fileOf = files.ToDictionary(file => file.Int("id")!.Value);
        return episodes.Where(episode => episode.Id("episodeFileId") is { } id && fileOf.ContainsKey(id))
            .GroupBy(episode => episode.Int("episodeFileId")!.Value)
            .SelectMany(sameFile => sameFile.OrderBy(episode => episode.Int("episodeNumber")).Select((episode, index) =>
            {
                var file = fileOf[sameFile.Key];
                var (quality, resolution, codec, languages) = FileDetails(file);
                return new EpisodeFile(episode.Int("seasonNumber") ?? 0, episode.Int("episodeNumber") ?? 0, index == 0 ? file.Long("size") : 0, file.Text("path"), quality, resolution, codec, languages) { AddedAt = file.Date("dateAdded") };
            })).ToList();
    }
}
