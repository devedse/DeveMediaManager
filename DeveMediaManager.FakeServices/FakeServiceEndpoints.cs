using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace DeveMediaManager.FakeServices;

/// <summary>
/// The parts of the real APIs that the app uses, each under its own base path. How they behave, down to the status codes
/// and the empty texts, was checked against the real ones.
/// </summary>
public static partial class FakeServiceEndpoints
{
    public const string Secret = "demo";
    private const string PlexServerId = "0123456789abcdef0123456789abcdef01234567";

    public static WebApplication CreateApp(string[] args, FakeLibrary library)
    {
        var builder = WebApplication.CreateBuilder(args);
        // Names exactly as written below, because Plex uses a mix of upper and lower case.
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = null);
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            var service = http.Request.Path.Value!.Split('/').ElementAtOrDefault(1) ?? "";
            if (library.Faults.TryGetValue(service, out var fault) && fault is FakeFault.Down or FakeFault.Moved)
            {
                http.Response.StatusCode = fault == FakeFault.Down ? 503 : 307;
                if (fault == FakeFault.Moved) http.Response.Headers.Location = $"/new{http.Request.Path}{http.Request.QueryString}";
                return;
            }

            await next();
        });

        MapServarr(app, library, isMovie: true);
        MapServarr(app, library, isMovie: false);
        MapPlex(app, library);
        MapPlexTv(app);
        MapTautulli(app, library);
        MapSeerr(app, library);
        MapQBittorrent(app, library);
        MapNzbGet(app, library);
        app.MapGet("/maintainerr/api/settings/database/download", (HttpContext http) => Results.Bytes(FakeMaintainerr.CreateBackup($"{http.Request.Scheme}://{http.Request.Host}", Secret), "application/x-sqlite3", "maintainerr.sqlite"));
        return app;
    }

    private static bool Has(this FakeLibrary library, string service, FakeFault fault) => library.Faults.TryGetValue(service, out var found) && found == fault;

    private static void MapServarr(WebApplication app, FakeLibrary library, bool isMovie)
    {
        var (path, name, resource) = isMovie ? ("radarr", "Radarr", "movie") : ("sonarr", "Sonarr", "series");
        IEnumerable<FakeTitle> Titles() => library.Titles.Where(t => t.IsMovie == isMovie && t.IsManaged);

        var api = app.MapGroup($"/{path}/api/v3").RequireHeader("X-Api-Key", 401);
        api.MapGet("/system/status", () => new { appName = name, version = isMovie ? "6.1.0.1" : "4.0.17.1" });
        api.MapGet("/tag", () => FakeLibrary.TagNames.Select((label, index) => new { id = index + 1, label }));
        api.MapGet($"/{resource}", () => library.Has(path, FakeFault.Empty) ? Results.Json(Array.Empty<object>())
            : library.Has(path, FakeFault.Odd) ? Results.Json(new { message = "Loading" })
            : Results.Json(Titles().Select(t => isMovie ? ToMovie(t) : ToSeries(t)).Append(ToWanted(isMovie))));
        api.MapGet("/mediacover/{id:int}/{file}", (int id) => Titles().FirstOrDefault(t => t.Id == id) is { } title ? Results.Text(DrawPoster(title), "image/svg+xml") : Results.NotFound());
        if (isMovie) return;

        api.MapGet("/episode", (int seriesId) => Titles().Where(t => t.Id == seriesId).SelectMany(t => t.Seasons.SelectMany(s => Enumerable.Range(1, s.Episodes).Select(e => new
        {
            id = FileId(t, s.Number, e), seriesId, seasonNumber = s.Number, episodeNumber = e, title = $"Part {e}", hasFile = s.OnDisk.Contains(e), episodeFileId = s.OnDisk.Contains(e) ? FileId(t, s.Number, e) : 0
        }))));
        api.MapGet("/episodefile", (int seriesId) => Titles().Where(t => t.Id == seriesId).SelectMany(t => t.Seasons.SelectMany(s => s.OnDisk.Select(e => new
        {
            id = FileId(t, s.Number, e), seriesId, seasonNumber = s.Number, path = t.EpisodeFile(s.Number, e), size = s.SizeBytes / s.OnDisk.Count,
            quality = Quality(t), mediaInfo = MediaInfo(t), languages = new[] { new { id = 1, name = t.Language } }
        }))));
    }

    private static int FileId(FakeTitle title, int season, int episode) => title.Id * 10_000 + season * 100 + episode;

    private static object Quality(FakeTitle t) => new { quality = new { id = 1, name = t.Quality, source = t.Is4K || t.IsBluray ? "bluray" : "webdl", resolution = t.Is4K ? 2160 : 1080 } };

    private static object MediaInfo(FakeTitle t) => new { resolution = t.Is4K ? "3840x2160" : "1920x1080", videoCodec = t.Is4K ? "x265" : "x264" };

    private static object ToMovie(FakeTitle t) => new
    {
        id = t.Id, title = t.Title, sortTitle = t.Title.ToLowerInvariant(), year = t.Year, tmdbId = t.DatabaseId, imdbId = $"tt{t.DatabaseId}", path = t.Folder, sizeOnDisk = t.SizeBytes, added = t.AddedAt, status = "released", monitored = t.Id % 6 != 0,
        genres = t.Genres, tags = t.Tags, runtime = t.Minutes, certification = t.Certification, studio = t.Studio, ratings = new { imdb = new { votes = 1200, value = t.Rating, type = "user" }, tmdb = new { votes = 90, value = t.Rating - 0.3, type = "user" } },
        images = new[] { new { coverType = "poster", url = $"/MediaCover/{t.Id}/poster.jpg?h=v{t.Id}" } },
        movieFile = new { id = t.Id, path = t.MovieFile, size = t.SizeBytes, dateAdded = t.AddedAt, quality = Quality(t), mediaInfo = MediaInfo(t), languages = new[] { new { id = 1, name = t.Language } } }
    };

    private static object ToSeries(FakeTitle t) => new
    {
        id = t.Id, title = t.Title, sortTitle = t.Title.ToLowerInvariant(), year = t.Year, tvdbId = t.DatabaseId, tmdbId = 0, path = t.Folder, added = t.AddedAt, status = t.Id % 3 == 0 ? "continuing" : "ended", monitored = t.Id % 6 != 0,
        genres = t.Genres, tags = t.Tags, runtime = t.Minutes, certification = t.Certification, network = t.Studio, ratings = new { votes = 300, value = t.Rating },
        images = new[] { new { coverType = "banner", url = "/MediaCover/banner.jpg" }, new { coverType = "poster", url = $"/MediaCover/{t.Id}/poster.jpg?lastWrite={t.Id}" } },
        statistics = new { sizeOnDisk = t.SizeBytes, totalEpisodeCount = t.Seasons.Sum(s => s.Episodes), episodeFileCount = t.Seasons.Sum(s => s.OnDisk.Count) },
        seasons = t.Seasons.Select(s => new { seasonNumber = s.Number, monitored = true, statistics = new { sizeOnDisk = s.SizeBytes, totalEpisodeCount = s.Episodes, episodeFileCount = s.OnDisk.Count } })
    };

    /// <summary>Something that was asked for but isn't there yet. The real lists have those as well.</summary>
    private static object ToWanted(bool isMovie) => new
    {
        id = 99_000, title = "Not Out Yet", sortTitle = "not out yet", year = 0, tmdbId = isMovie ? 990_000 : 0, tvdbId = isMovie ? 0 : 990_000, sizeOnDisk = 0, monitored = true, status = "announced", genres = Array.Empty<string>(), tags = Array.Empty<int>(),
        added = "0001-01-01T00:00:00Z", statistics = new { sizeOnDisk = 0, totalEpisodeCount = 0, episodeFileCount = 0 }, seasons = Array.Empty<object>()
    };

    private static void MapPlex(WebApplication app, FakeLibrary library)
    {
        app.MapGet("/plex/identity", () => new { MediaContainer = new { size = 0, claimed = true, machineIdentifier = PlexServerId, version = "1.43.0.10162-b67a664ef" } });

        var api = app.MapGroup("/plex").RequireHeader("X-Plex-Token", 401);
        api.MapGet("/", () => new { MediaContainer = new { friendlyName = "Demo", machineIdentifier = PlexServerId, version = "1.43.0.10162-b67a664ef" } });
        // The owner is number 1 in here, whatever the number of the account is.
        api.MapGet("/accounts", () => new { MediaContainer = new { size = FakeLibrary.People.Length + 1, Account = FakeLibrary.People.Select(p => new { id = AccountId(p), name = p.Account }).Prepend(new { id = 0L, name = "" }) } });
        api.MapGet("/library/sections", () => new { MediaContainer = new { size = 3, Directory = new[] { new { key = "1", type = "movie", title = "Movies" }, new { key = "2", type = "show", title = "TV Shows" }, new { key = "3", type = "artist", title = "Music" } } } });
        api.MapGet("/library/sections/{key}/all", (string key, HttpContext http) => http.Request.Query.ContainsKey("viewCount>")
            ? Page(http, library, library.Marked.Where(m => m.Title.IsMovie == (key == "1")), ToMarked)
            : Page(http, library, library.Titles.Where(t => t.IsMovie == (key == "1")), ToPlexItem));
        api.MapGet("/library/metadata/{key:int}/allLeaves", (int key, HttpContext http) => Page(http, library, library.Titles.Where(t => t.RatingKey == key).SelectMany(t => t.Seasons.SelectMany(s => s.OnDisk.Select(e => (t, s, e)))), episode => new
        {
            ratingKey = EpisodeKey(episode.t, episode.s.Number, episode.e).ToString(), type = "episode", title = $"Part {episode.e}", parentIndex = episode.s.Number, index = episode.e,
            Media = PlexMedia(episode.t, episode.t.EpisodeFile(episode.s.Number, episode.e), episode.s.SizeBytes / episode.s.OnDisk.Count)
        }));
        // Only what was watched to the end gets in here.
        api.MapGet("/status/sessions/history/all", (HttpContext http) =>
        {
            var there = library.Titles.Select(t => t.RatingKey).ToHashSet();
            return Page(http, library, library.Plays.Where(p => p.IsFinished).OrderBy(p => p.StoppedAt), p => ToPlexHistory(p, there.Contains(p.Title.RatingKey)));
        });
        api.MapGet("/photo/:/transcode", (string url) => library.Titles.FirstOrDefault(t => url.StartsWith($"/library/metadata/{t.RatingKey}/")) is { } title ? Results.Text(DrawPoster(title), "image/svg+xml") : Results.NotFound());
    }

    private static long AccountId(FakePerson person) => person.IsOwner ? 1 : person.AccountId;

    private static int EpisodeKey(FakeTitle title, int season, int episode) => title.RatingKey * 1000 + season * 100 + episode;

    /// <summary>The total is only there when the request asks for a page. Nothing found means that the list itself is missing.</summary>
    private static object Page<T>(HttpContext http, FakeLibrary library, IEnumerable<T> all, Func<T, object> convert)
    {
        var items = library.Has("plex", FakeFault.Empty) ? [] : all.ToList();
        var headers = http.Request.Headers;
        if (!int.TryParse(headers["X-Plex-Container-Start"], out var start) || !int.TryParse(headers["X-Plex-Container-Size"], out var size)) return new { MediaContainer = new { size = items.Count, Metadata = items.Select(convert) } };
        var page = items.Skip(start).Take(size).ToList();
        if (library.Has("plex", FakeFault.Incomplete)) page = page.Take(items.Count / 2 - start).ToList();
        return page.Count == 0 ? new { MediaContainer = new { size = 0, totalSize = items.Count, offset = start } } : new { MediaContainer = new { size = page.Count, totalSize = items.Count, offset = start, Metadata = page.Select(convert) } };
    }

    private static object[] PlexMedia(FakeTitle t, string file, long size) =>
        [new { videoResolution = t.Is4K ? "4k" : "1080", height = t.Is4K ? 2160 : 1080, videoCodec = t.Is4K ? "hevc" : "h264", Part = new[] { new { file = file.Replace("/media/", "/data/"), size } } }];

    private static object ToPlexItem(FakeTitle t)
    {
        var common = new Dictionary<string, object>
        {
            ["ratingKey"] = t.RatingKey.ToString(), ["type"] = t.IsMovie ? "movie" : "show", ["title"] = t.Title, ["year"] = t.Year, ["addedAt"] = Unix(t.AddedAt), ["duration"] = t.Minutes * 60_000, ["contentRating"] = t.Certification,
            [t.IsMovie ? "studio" : "network"] = t.Studio, ["audienceRating"] = t.Rating, ["thumb"] = $"/library/metadata/{t.RatingKey}/thumb/{Unix(t.AddedAt)}", ["Genre"] = t.Genres.Select(genre => new { tag = genre }),
            ["Guid"] = new[] { new { id = $"{(t.IsMovie ? "tmdb" : "tvdb")}://{t.DatabaseId}" } }
        };
        if (t.IsMovie) common["Media"] = PlexMedia(t, t.MovieFile, t.SizeBytes);
        return common;
    }

    private static object ToMarked(FakePlay p) => p.Title.IsMovie
        ? new { ratingKey = p.Title.RatingKey.ToString(), type = "movie", title = p.Title.Title, year = p.Title.Year, viewCount = 1, lastViewedAt = Unix(p.StoppedAt) }
        : new { ratingKey = EpisodeKey(p.Title, p.Season, p.Episode).ToString(), type = "episode", title = $"Part {p.Episode}", grandparentTitle = p.Title.Title, grandparentRatingKey = p.Title.RatingKey.ToString(), parentIndex = p.Season, index = p.Episode, viewCount = 1, lastViewedAt = Unix(p.StoppedAt) };

    private static object ToPlexHistory(FakePlay p, bool isThere)
    {
        var row = new Dictionary<string, object>
        {
            ["historyKey"] = $"/status/sessions/history/{p.Id}", ["type"] = p.Title.IsMovie ? "movie" : "episode", ["title"] = p.Title.IsMovie ? p.Title.Title : $"Part {p.Episode}", ["viewedAt"] = Unix(p.StoppedAt.AddMinutes(-4)), ["accountID"] = AccountId(p.Person),
            ["originallyAvailableAt"] = $"{p.Title.Year}-06-01"
        };
        if (!p.Title.IsMovie) (row["grandparentTitle"], row["parentIndex"], row["index"]) = (p.Title.Title, p.Season, p.Episode);
        if (!isThere) return row; // Of what is gone, only the names are left.
        if (p.Title.IsMovie) row["ratingKey"] = p.Title.RatingKey.ToString();
        else (row["ratingKey"], row["grandparentKey"]) = (EpisodeKey(p.Title, p.Season, p.Episode).ToString(), $"/library/metadata/{p.Title.RatingKey}");
        return row;
    }

    private static void MapTautulli(WebApplication app, FakeLibrary library) => app.MapGet("/tautulli/api/v2", (string? apikey, string cmd, int? start, int? length, string? media_type) =>
    {
        IResult Answer(int status, string? message, object data) => Results.Json(new { response = new { result = status == 200 ? "success" : "error", message, data } }, statusCode: status);
        if (apikey != Secret) return Answer(401, "Invalid apikey", new { });
        if (cmd == "get_tautulli_info") return Answer(200, null, new { tautulli_version = "v2.17.0" });
        if (cmd == "get_server_info") return Answer(200, null, new { pms_name = "Demo", pms_identifier = PlexServerId });
        if (cmd != "get_history") return Answer(400, $"Unknown command: {cmd}", new { });
        if (library.Has("tautulli", FakeFault.Odd)) return Answer(200, null, new { });

        var types = media_type?.Split(',') ?? ["movie", "episode"];
        var all = library.Has("tautulli", FakeFault.Empty) ? [] : library.Plays.Where(library.IsKnownToTautulli).Where(p => types.Contains(p.Title.IsMovie ? "movie" : "episode")).OrderBy(p => p.StoppedAt).ToList();
        var page = all.Skip(start ?? 0).Take(length ?? 25).ToList();
        if (library.Has("tautulli", FakeFault.Incomplete)) page = page.Take(all.Count / 2 - (start ?? 0)).ToList();
        return Answer(200, null, new { recordsFiltered = all.Count, recordsTotal = all.Count, data = page.Select(ToTautulliRow) });
    });

    /// <summary>It sends empty texts for values that don't apply.</summary>
    private static object ToTautulliRow(FakePlay p) => new
    {
        row_id = p.Id, reference_id = p.Id, media_type = p.Title.IsMovie ? "movie" : "episode", friendly_name = p.Person.Name, user = p.Person.Account, user_id = p.Person.AccountId, started = Unix(p.StoppedAt.AddSeconds(-p.Seconds)), stopped = Unix(p.StoppedAt),
        play_duration = p.Seconds, percent_complete = p.Percent, watched_status = p.IsFinished ? 1 : p.Percent >= 50 ? 0.5 : 0, live = 0, year = p.Title.Year, rating_key = p.Title.IsMovie ? p.Title.RatingKey : EpisodeKey(p.Title, p.Season, p.Episode),
        title = p.Title.IsMovie ? p.Title.Title : $"Part {p.Episode}", grandparent_rating_key = p.Title.IsMovie ? (object)"" : p.Title.RatingKey, grandparent_title = p.Title.IsMovie ? "" : p.Title.Title,
        parent_media_index = p.Title.IsMovie ? (object)"" : p.Season, media_index = p.Title.IsMovie ? (object)"" : p.Episode
    };

    private static void MapSeerr(WebApplication app, FakeLibrary library)
    {
        var api = app.MapGroup("/seerr/api/v1").RequireHeader("X-Api-Key", 403);
        api.MapGet("/settings/about", () => new { version = "3.2.0", totalRequests = library.Requests.Count });
        api.MapGet("/request", (int take, int skip) =>
        {
            var all = library.Has("seerr", FakeFault.Empty) ? [] : library.Requests.OrderByDescending(r => r.Id).ToList();
            var page = all.Skip(skip).Take(take).ToList();
            if (library.Has("seerr", FakeFault.Incomplete)) page = page.Take(all.Count / 2 - skip).ToList();
            return new { pageInfo = new { pages = (all.Count + take - 1) / take, pageSize = take, results = all.Count, page = skip / take + 1 }, results = page.Select(ToRequest) };
        });
    }

    private static object ToRequest(FakeRequest r) => new
    {
        id = r.Id, status = r.IsDeclined ? 3 : 5, createdAt = r.CreatedAt, type = r.Title.IsMovie ? "movie" : "tv", is4k = false, seasons = r.Seasons.Select(number => new { seasonNumber = number, status = r.IsDeclined ? 3 : 5 }),
        // Everyone can choose another name in Seerr than the one of their account.
        requestedBy = new { id = r.Person.AccountId - 4000, displayName = $"{r.Person.Name} S.", plexUsername = r.Person.Account, plexId = r.Person.AccountId, email = $"{r.Person.Name.ToLowerInvariant()}@example.org" },
        media = new { mediaType = r.Title.IsMovie ? "movie" : "tv", tmdbId = r.Title.IsMovie ? r.Title.DatabaseId : 123, tvdbId = r.Title.IsMovie ? (int?)null : r.Title.DatabaseId, status = 5 }
    };

    private static void MapQBittorrent(WebApplication app, FakeLibrary library)
    {
        app.MapPost("/qbittorrent/api/v2/auth/login", async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync();
            if (form["username"] != Secret || form["password"] != Secret) return Results.Text("Unauthorized", statusCode: 401);
            http.Response.Cookies.Append("QBT_SID_8080", Secret);
            return Results.NoContent();
        });

        var api = app.MapGroup("/qbittorrent/api/v2");
        api.AddEndpointFilter(async (context, next) =>
            context.HttpContext.Request.Cookies["QBT_SID_8080"] == Secret || context.HttpContext.Request.Headers.Authorization == $"Bearer {Secret}" ? await next(context) : Results.Text("Forbidden", statusCode: 403));
        api.MapGet("/app/version", () => Results.Text("v5.2.0"));
        api.MapGet("/torrents/info", () => library.Torrents.Select(t => new
        {
            hash = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(t.Name))), name = t.Name, size = t.SizeBytes, progress = t.Progress, state = t.State, category = t.Category, save_path = t.Folder, content_path = $"{t.Folder}/{t.Name}",
            // The address of a tracker often has the personal key of the user in it.
            tracker = $"https://{t.Tracker}/personal-key-of-the-user/announce", added_on = Unix(t.AddedAt), completion_on = t.Progress >= 1 ? Unix(t.AddedAt.AddHours(2)) : -1, ratio = t.Ratio, uploaded = (long)(t.SizeBytes * t.Ratio),
            seeding_time = t.State == "stalledUP" ? (long)Math.Max(0, (DateTime.UtcNow - t.AddedAt.AddHours(2)).TotalSeconds) : t.Progress >= 1 ? 14 * 86400 : 0
        }));
    }

    private static void MapNzbGet(WebApplication app, FakeLibrary library)
    {
        var login = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Secret}:{Secret}"));
        app.MapGet("/nzbget/jsonrpc/{method}", (string method, HttpContext http) =>
        {
            if (http.Request.Headers.Authorization != login) return Results.Unauthorized();
            return Results.Json(new { version = "1.1", result = method switch
            {
                "version" => "26.0",
                "listgroups" => new[] { new { NZBID = 9001, NZBName = "Winter.Tide.S03.1080p.WEB", Category = "tv", Status = "DOWNLOADING", DestDir = "/downloads/intermediate/Winter.Tide.S03", FileSizeHi = 4, FileSizeLo = 0, RemainingSizeHi = 1, RemainingSizeLo = 0 } },
                // Sizes come in two halves of 32 bits.
                "history" => library.Usenet.Select(d => new { NZBID = d.Id, d.Name, d.Category, d.Status, DestDir = $"/downloads/completed/{d.Category}/{d.Name}", FinalDir = "", HistoryTime = Unix(d.FinishedAt), FileSizeHi = d.SizeBytes >> 32, FileSizeLo = d.SizeBytes & uint.MaxValue }).OrderByDescending(d => d.HistoryTime),
                _ => (object?)null
            } });
        });
    }

    private static long Unix(DateTime date) => new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)).ToUnixTimeSeconds();

    private static RouteGroupBuilder RequireHeader(this RouteGroupBuilder group, string header, int refusal)
    {
        group.AddEndpointFilter(async (context, next) => context.HttpContext.Request.Headers[header] == Secret ? await next(context) : Results.StatusCode(refusal));
        return group;
    }

    private static string DrawPoster(FakeTitle title)
    {
        var hue = title.DatabaseId * 47 % 360;
        var words = title.Title.Split(' ');
        var lines = string.Concat(words.Select((word, i) => $"<text x='18' y='{300 - (words.Length - 1 - i) * 38}' font-size='34'>{WebUtility.HtmlEncode(word)}</text>"));
        return $"""
            <svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 250 375'>
              <defs><linearGradient id='g' x1='0' y1='0' x2='1' y2='1'><stop offset='0' stop-color='hsl({hue} 60% 45%)'/><stop offset='1' stop-color='hsl({(hue + 50) % 360} 65% 14%)'/></linearGradient></defs>
              <rect width='250' height='375' fill='url(#g)'/><circle cx='{60 + title.Id * 31 % 140}' cy='{80 + title.Id * 17 % 70}' r='{30 + title.Id % 5 * 9}' fill='hsl({(hue + 40) % 360} 80% 75%)' opacity='.55'/>
              <g fill='white' font-family='Georgia, serif' font-weight='bold'>{lines}</g><text x='18' y='340' fill='white' opacity='.7' font-family='sans-serif' font-size='18'>{title.Year}</text>
            </svg>
            """;
    }
}
