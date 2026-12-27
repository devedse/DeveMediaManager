using System.Globalization;
using System.Net;
using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

public sealed class PlexIntegration(ServiceHttp http) : IMediaServer, IWatchHistorySource
{
    private const int PageSize = 500;

    /// <summary>Plex numbers the owner of the server 1, while every other service uses the number of the account at plex.tv.</summary>
    private const long OwnerId = 1;

    public ServiceDefinition Definition { get; } = new("plex", "Plex", ServiceGroups.MediaServer,
        "Your media server: what is in your libraries, and what everyone watched on it.", CredentialKind.PlexSignIn, 32400, "https://support.plex.tv/articles/", HasLibraries: true);

    public bool IsDetailed => false;

    public async Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        // Anyone may ask who it is. Whether the token works only shows when asking for something else.
        var identity = await GetAsync(service, "/identity", ct);
        var (version, id) = (identity.Text("version"), identity.Text("machineIdentifier"));
        if (version is null || id is null) throw ServiceHttp.NotTheService(service);
        await GetAsync(service, "/library/sections", ct);
        try
        {
            await GetAsync(service, "/accounts", ct);
        }
        catch (ServiceException ex) when (ex.Problem == ServiceProblem.Refused)
        {
            throw new ServiceException(ServiceProblem.Refused, $"{service.Name} lets this account in, but doesn't show it who watched what. Sign in with the account that owns the server.", ex);
        }

        var name = "Plex";
        try
        {
            name = (await GetAsync(service, "/", ct)).Text("friendlyName") ?? name;
        }
        catch (ServiceException)
        {
            // Some reverse proxies keep this address for themselves. Only the name is missed then.
        }

        return new ServiceInfo($"{name} (Plex {version.Split('-')[0]})", id);
    }

    public async Task<IReadOnlyList<ServerLibrary>> GetLibrariesAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var serverId = await GetServerIdAsync(service, ct);
        return (await GetSectionsAsync(service, new HashSet<MediaKind> { MediaKind.Movie, MediaKind.Series }, ct)).Select(library => new ServerLibrary(LibraryId(serverId, library.Section), library.Section.Text("title") ?? "Unknown", library.Kind)).ToList();
    }

    private static string LibraryId(string serverId, JsonElement section) => $"{serverId}:{section.Text("key")}";

    public async Task<IReadOnlyList<MediaServerEntry>> GetItemsAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct)
    {
        var serverId = await GetServerIdAsync(service, ct);
        var items = new List<MediaServerEntry>();
        foreach (var (section, kind) in await GetSectionsAsync(service, kinds, ct))
        {
            var rows = await GetPagesAsync(service, $"/library/sections/{section.Text("key")}/all?includeGuids=1", $"titles in {section.Text("title")}", "ratingKey", ct);
            // What is in its trash has no files anymore. Plex keeps it there until it is sure that the disk wasn't just gone for a moment.
            items.AddRange(rows.Where(row => row.Get("deletedAt") is null).Select(row => Parse(row, kind, serverId, section.Text("title"), LibraryId(serverId, section))));
        }

        return items;
    }

    public async Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, string ratingKey, CancellationToken ct) =>
        (await GetPagesAsync(service, $"/library/metadata/{ratingKey}/allLeaves", "episodes", "ratingKey", ct)).Select(ParseEpisode).ToList();

    public async Task<IReadOnlyList<PlayingEntry>> GetPlayingAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var answer = await GetAsync(service, "/status/sessions", ct);
        var sessions = answer.Get("Metadata").Items().ToList();
        if (answer.Int("size") is not { } size) throw ServiceHttp.Unexpected(service, "number of people who are watching");
        if (sessions.Count != size) throw ServiceHttp.Incomplete(service, "people who are watching", sessions.Count, size);
        var playing = new List<PlayingEntry>();
        foreach (var session in sessions)
        {
            // Music, photos, trailers and live television are no titles of the library, and don't always have a number.
            if (session.Text("type") is not (null or "movie" or "episode") || session.Bool("live") == true) continue;
            var key = session.Text(session.Text("type") == "episode" ? "grandparentRatingKey" : "ratingKey") ?? throw ServiceHttp.Unexpected(service, "title that someone is watching");
            playing.Add(new PlayingEntry(key, session.Get("User")?.Text("title") ?? "Someone"));
        }

        return playing;
    }

    public async Task RefreshAsync(ServiceEndpoint service, string ratingKey, CancellationToken ct)
    {
        if (await FindAsync(service, ratingKey, ct) is not { } item || item.Id("librarySectionID") is not { } section) return;
        var isMovie = item.Text("type") == "movie";
        var file = isMovie ? Files(item).Select(part => part.Path).FirstOrDefault() : null;
        var folder = isMovie ? file?[..Math.Max(0, file.LastIndexOfAny(['/', '\\']))] : item.Get("Location").Items().Select(location => location.Text("path")).FirstOrDefault();
        await http.ChangeAsync(service, HttpMethod.Get, $"/library/sections/{section}/refresh{(string.IsNullOrEmpty(folder) ? "" : $"?path={Uri.EscapeDataString(folder)}")}", ct, headers => AddHeaders(headers, service));
    }

    public async Task<TitleDetails?> FindTitleAsync(ServiceEndpoint service, MediaKind kind, int externalId, CancellationToken ct)
    {
        if (await FindAsync(service, externalId.ToString(CultureInfo.InvariantCulture), ct) is not { } item) return null;
        if (item.Text("type") != (kind == MediaKind.Movie ? "movie" : "show")) return null; // The number was used again for something else.
        var ids = item.Get("Guid").Items().Select(guid => guid.Text("id") ?? "").ToList();
        int? Id(string name) => ids.Where(id => id.StartsWith(name + "://", StringComparison.Ordinal)).Select(id => int.TryParse(id[(name.Length + 3)..], out var number) ? number : (int?)null).FirstOrDefault();
        var files = kind == MediaKind.Movie ? Files(item) : (await GetEpisodesAsync(service, externalId.ToString(CultureInfo.InvariantCulture), ct)).Where(episode => episode.Path is not null).Select(episode => new TitleFile(episode.Path!, episode.SizeBytes, episode.SeasonNumber, episode.AddedAt)).DistinctBy(file => file.Path).ToList();
        return new TitleDetails(item.Text("title") ?? "Unknown", Id("tmdb"), Id("tvdb"), files);
    }

    public Task RemoveTitleAsync(ServiceEndpoint service, MediaKind kind, int externalId, CancellationToken ct) => DeleteAsync(service, externalId.ToString(CultureInfo.InvariantCulture), ct);

    public async Task<IReadOnlyList<string>> RemoveSeasonsAsync(ServiceEndpoint service, int externalId, IReadOnlySet<int> seasons, CancellationToken ct)
    {
        var children = (await GetAsync(service, $"/library/metadata/{externalId}/children", ct)).Get("Metadata").List(service, "list of seasons");
        foreach (var season in children.Where(season => season.Text("ratingKey") is not null && seasons.Contains(season.Int("index") ?? -1))) await DeleteAsync(service, season.Text("ratingKey")!, ct);
        return [];
    }

    private async Task DeleteAsync(ServiceEndpoint service, string ratingKey, CancellationToken ct)
    {
        try
        {
            await http.ChangeAsync(service, HttpMethod.Delete, $"/library/metadata/{ratingKey}", ct, headers => AddHeaders(headers, service));
        }
        catch (ServiceException ex) when (ex.Problem is ServiceProblem.Refused || ex.Status == HttpStatusCode.BadRequest)
        {
            throw new ServiceException(ServiceProblem.Refused, $"{service.Name} doesn't allow this app to remove files. Turn on \"Allow media deletion\" in Plex, under Settings → Library.", ex);
        }
    }

    /// <summary>Returns null when it isn't there anymore.</summary>
    private async Task<JsonElement?> FindAsync(ServiceEndpoint service, string ratingKey, CancellationToken ct)
    {
        try
        {
            return (await GetAsync(service, $"/library/metadata/{ratingKey}?includeGuids=1", ct)).Get("Metadata").Items().Select(item => (JsonElement?)item).FirstOrDefault();
        }
        catch (ServiceException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            await GetServerIdAsync(service, ct); // With a wrong address nothing is found either.
            return null;
        }
    }

    private static List<TitleFile> Files(JsonElement item) =>
        item.Get("Media").Items().SelectMany(version => version.Get("Part").Items()).Where(part => part.Text("file") is not null).Select(part => new TitleFile(part.Text("file")!, part.Long("size"))).ToList();

    public async Task<PlayHistory> GetPlaysAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct)
    {
        var names = (await GetAsync(service, "/accounts", ct)).Get("Account").List(service, "list of accounts")
            .Where(account => account.Text("name") is not null).DistinctBy(account => account.Long("id")).ToDictionary(account => account.Long("id"), account => account.Text("name")!);
        var rows = await GetPagesAsync(service, "/status/sessions/history/all?sort=viewedAt:asc", "plays", "historyKey", ct);
        var plays = rows.Select(row => ParsePlay(row, names)).OfType<PlayEntry>().Where(play => kinds.Contains(play.Kind)).ToList();

        var playedByOwner = rows.Where(row => row.Long("accountID") == OwnerId).Select(row => row.Text("ratingKey")).ToHashSet();
        foreach (var (section, kind) in await GetSectionsAsync(service, kinds, ct))
        {
            var seen = await GetPagesAsync(service, $"/library/sections/{section.Text("key")}/all?type={(kind == MediaKind.Movie ? 1 : 4)}&viewCount%3E=1", $"watched titles in {section.Text("title")}", "ratingKey", ct);
            plays.AddRange(seen.Where(row => !playedByOwner.Contains(row.Text("ratingKey"))).Select(row => ParseMarked(row, names.GetValueOrDefault(OwnerId))).OfType<PlayEntry>());
        }

        return new PlayHistory(await GetServerIdAsync(service, ct), plays);
    }

    /// <summary>The libraries with movies or series. There can be more of each.</summary>
    private async Task<List<(JsonElement Section, MediaKind Kind)>> GetSectionsAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct) =>
        (await GetAsync(service, "/library/sections", ct)).Get("Directory").List(service, "list of libraries")
            .Select(section => (Section: section, Kind: section.Text("type") switch { "movie" => MediaKind.Movie, "show" => MediaKind.Series, _ => (MediaKind?)null }))
            .Where(library => library.Kind is { } kind && kinds.Contains(kind)).Select(library => (library.Section, library.Kind!.Value)).ToList();

    public Task<HttpResponseMessage> GetPosterAsync(ServiceEndpoint service, MediaItem item, CancellationToken ct)
    {
        // The address of a picture has the time it last changed in it, so that is its version as well.
        var request = new HttpRequestMessage(HttpMethod.Get, ServiceHttp.BuildUri(service, $"/photo/:/transcode?width=333&height=500&minSize=1&upscale=1&url={Uri.EscapeDataString(item.PosterVersion ?? "")}"));
        AddHeaders(request.Headers, service);
        return http.SendAsync(service, request, ct);
    }

    internal static MediaServerEntry Parse(JsonElement item, MediaKind kind, string serverId, string? library, string? libraryId = null)
    {
        var ids = item.Get("Guid").Items().Select(guid => guid.Text("id")?.Split("://")).Where(parts => parts is { Length: 2 })
            .GroupBy(parts => parts![0]).ToDictionary(group => group.Key, group => group.First()![1]);
        var versions = item.Get("Media").Items().ToList();
        var best = versions.OrderByDescending(version => version.Int("height") ?? 0).FirstOrDefault();
        var parts = versions.SelectMany(version => version.Get("Part").Items()).ToList();
        var title = item.Text("title") ?? "Unknown";
        var isMovie = kind == MediaKind.Movie;
        return new MediaServerEntry(kind, serverId, item.Text("ratingKey")!, new LibraryEntry(item.Int("ratingKey") ?? 0, title, item.Text("titleSort") ?? title)
        {
            Year = item.Id("year"),
            TmdbId = ParseId(ids, "tmdb"),
            TvdbId = ParseId(ids, "tvdb"),
            ImdbId = ids.GetValueOrDefault("imdb"),
            Path = parts.Select(part => part.Text("file")).FirstOrDefault(),
            OtherPaths = parts.Skip(1).Select(part => part.Text("file")).OfType<string>().ToList(),
            FileKey = MediaNames.FileKey(parts.Select(part => part.Text("file")).FirstOrDefault()),
            Library = library,
            LibraryId = libraryId,
            SizeBytes = parts.Sum(part => part.Long("size")),
            AddedAt = item.UnixDate("addedAt"),
            Genres = item.Get("Genre").Items().Select(genre => genre.Text("tag")).OfType<string>().ToList(),
            Rating = item.Number("audienceRating") ?? item.Number("rating"),
            // Of a series this is the length of an episode.
            RuntimeMinutes = item.Long("duration") is > 0 and var milliseconds ? (int)Math.Max(1, Math.Round(milliseconds / 60_000.0)) : null,
            Certification = item.Text("contentRating"),
            Studio = item.Text(isMovie ? "studio" : "network") ?? item.Text("studio"),
            Resolution = MediaNames.Resolution(best.Text("videoResolution")),
            VideoCodec = MediaNames.Codec(best.Text("videoCodec")),
            PosterVersion = item.Text("thumb")
        });
    }

    internal static EpisodeFile ParseEpisode(JsonElement episode)
    {
        var versions = episode.Get("Media").Items().ToList();
        var parts = versions.SelectMany(version => version.Get("Part").Items()).ToList();
        var best = versions.OrderByDescending(version => version.Int("height") ?? 0).FirstOrDefault();
        return new EpisodeFile(episode.Int("parentIndex") ?? 0, episode.Int("index") ?? 0, parts.Sum(part => part.Long("size")), parts.Select(part => part.Text("file")).FirstOrDefault(), null,
            MediaNames.Resolution(best.Text("videoResolution")), MediaNames.Codec(best.Text("videoCodec")), [])
        {
            AddedAt = episode.UnixDate("addedAt"),
            OtherPaths = parts.Skip(1).Select(part => part.Text("file")).OfType<string>().ToList()
        };
    }

    /// <summary>
    /// Plex only adds something to its history once it is watched to the end, and doesn't say how long that took. Of titles
    /// that are gone, only the name is left.
    /// </summary>
    internal static PlayEntry? ParsePlay(JsonElement row, Dictionary<long, string> names)
    {
        MediaKind? kind = row.Text("type") switch { "movie" => MediaKind.Movie, "episode" => MediaKind.Series, _ => null };
        if (kind is null || row.UnixDate("viewedAt") is not { } watchedAt || !long.TryParse(row.Text("historyKey")?.Split('/')[^1], out var id)) return null;

        var isEpisode = kind == MediaKind.Series;
        var account = row.Long("accountID");
        var name = names.GetValueOrDefault(account);
        return new PlayEntry(id, kind.Value, row.Text(isEpisode ? "grandparentTitle" : "title") ?? "Unknown", watchedAt)
        {
            RatingKey = isEpisode ? row.Text("grandparentKey")?.Split('/')[^1] : row.Text("ratingKey"),
            Year = isEpisode ? null : row.Date("originallyAvailableAt")?.Year,
            SeasonNumber = isEpisode ? row.Int("parentIndex") : null,
            EpisodeNumber = isEpisode ? row.Int("index") : null,
            EpisodeTitle = isEpisode ? row.Text("title") : null,
            UserName = name ?? $"Former user {account}",
            AccountId = account > OwnerId ? account : null,
            AccountName = name,
            PercentComplete = 100,
            Completed = true
        };
    }

    /// <summary>
    /// What was marked as watched by hand is not in the history, but Plex shows it as watched all the same. It only tells
    /// that about the account of the token, which is the owner.
    /// </summary>
    internal static PlayEntry? ParseMarked(JsonElement item, string? owner)
    {
        if (item.UnixDate("lastViewedAt") is not { } markedAt || item.Int("ratingKey") is not { } key) return null;
        var isEpisode = item.Text("type") == "episode";
        return new PlayEntry(-key, isEpisode ? MediaKind.Series : MediaKind.Movie, item.Text(isEpisode ? "grandparentTitle" : "title") ?? "Unknown", markedAt)
        {
            RatingKey = item.Text(isEpisode ? "grandparentRatingKey" : "ratingKey"),
            Year = isEpisode ? null : item.Id("year"),
            SeasonNumber = isEpisode ? item.Int("parentIndex") : null,
            EpisodeNumber = isEpisode ? item.Int("index") : null,
            EpisodeTitle = isEpisode ? item.Text("title") : null,
            UserName = owner ?? "Owner",
            AccountName = owner,
            PercentComplete = 100,
            Completed = true,
            IsMarked = true
        };
    }

    private static int? ParseId(Dictionary<string, string> ids, string key) => int.TryParse(ids.GetValueOrDefault(key), out var id) ? id : null;

    private async Task<string> GetServerIdAsync(ServiceEndpoint service, CancellationToken ct) =>
        (await GetAsync(service, "/identity", ct)).Text("machineIdentifier") ?? throw ServiceHttp.NotTheService(service);

    /// <summary>
    /// Reads a list page by page. Without asking for pages Plex doesn't say how long the list is, and then there is no way
    /// to tell that a part is missing.
    /// </summary>
    private async Task<IReadOnlyList<JsonElement>> GetPagesAsync(ServiceEndpoint service, string path, string what, string key, CancellationToken ct)
    {
        var found = new Dictionary<string, JsonElement>();
        for (var start = 0; ;)
        {
            var page = await GetAsync(service, path, ct, headers =>
            {
                headers.Add("X-Plex-Container-Start", start.ToString());
                headers.Add("X-Plex-Container-Size", PageSize.ToString());
            });
            var rows = page.Get("Metadata").Items().ToList();
            if (page.Int("totalSize") is not { } total) throw ServiceHttp.Unexpected(service, $"number of {what}");
            foreach (var row in rows) found[row.Text(key) ?? throw ServiceHttp.Unexpected(service, $"ids of the {what}")] = row;

            start += rows.Count;
            if (rows.Count > 0 && start < total) continue;
            return found.Count >= total ? found.Values.ToList() : throw ServiceHttp.Incomplete(service, what, found.Count, total);
        }
    }

    private async Task<JsonElement> GetAsync(ServiceEndpoint service, string path, CancellationToken ct, Action<System.Net.Http.Headers.HttpRequestHeaders>? paging = null)
    {
        var answer = await http.GetJsonAsync(service, path, ct, headers =>
        {
            AddHeaders(headers, service);
            paging?.Invoke(headers);
        });
        return answer.Get("MediaContainer") ?? throw ServiceHttp.NotTheService(service);
    }

    private static void AddHeaders(System.Net.Http.Headers.HttpRequestHeaders headers, ServiceEndpoint service)
    {
        headers.Add("X-Plex-Token", service.ApiKey);
        headers.Add("X-Plex-Product", "DeveMediaManager");
    }
}
