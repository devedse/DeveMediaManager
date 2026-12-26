using System.Net;
using System.Text;

namespace DeveMediaManager.FakeServices;

/// <summary>The parts of the real APIs that the app uses, each under its own base path.</summary>
public static class FakeServiceEndpoints
{
    public const string Secret = "demo";

    public static WebApplication CreateApp(string[] args, FakeLibrary library)
    {
        var builder = WebApplication.CreateBuilder(args);
        // Names exactly as written below, because Plex uses a mix of upper and lower case.
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = null);
        var app = builder.Build();
        MapServarr(app, "/radarr", "Radarr", "movie", library.Titles.Where(t => t.IsMovie).ToList(), ToMovie);
        MapServarr(app, "/sonarr", "Sonarr", "series", library.Titles.Where(t => !t.IsMovie).ToList(), ToSeries);
        MapPlex(app, library);
        MapTautulli(app, library);
        MapSeerr(app, library);
        MapDownloadClients(app);
        return app;
    }

    private static void MapServarr(WebApplication app, string path, string name, string resource, IReadOnlyList<FakeTitle> titles, Func<FakeTitle, object> convert)
    {
        var api = app.MapGroup($"{path}/api/v3").RequireHeader("X-Api-Key");
        api.MapGet("/system/status", () => new { appName = name, version = "5.1.0" });
        api.MapGet($"/{resource}", () => titles.Select(convert));
        api.MapGet("/mediacover/{id:int}/{file}", (int id) => titles.FirstOrDefault(t => t.Id == id) is { } title ? Results.Text(DrawPoster(title), "image/svg+xml") : Results.NotFound());
    }

    private static object ToMovie(FakeTitle t) => new
    {
        id = t.Id, title = t.Title, sortTitle = SortTitle(t), year = t.Year, tmdbId = t.DatabaseId, path = $"/data/media/movies/{t.Title} ({t.Year})", sizeOnDisk = t.SizeBytes, added = t.AddedAt,
        movieFile = new { dateAdded = t.AddedAt, quality = new { quality = new { name = t.Quality } } }
    };

    private static object ToSeries(FakeTitle t) => new
    {
        id = t.Id, title = t.Title, sortTitle = SortTitle(t), year = t.Year, tvdbId = t.DatabaseId, path = $"/data/media/tv/{t.Title} ({t.Year})", added = t.AddedAt, status = t.Id % 3 == 0 ? "continuing" : "ended",
        statistics = new { sizeOnDisk = t.SizeBytes, totalEpisodeCount = t.Seasons.Sum(s => s.Episodes), episodeFileCount = t.Seasons.Sum(s => s.Episodes) },
        seasons = t.Seasons.Select(s => new { seasonNumber = s.Number, statistics = new { sizeOnDisk = s.SizeBytes, totalEpisodeCount = s.Episodes, episodeFileCount = s.Episodes } })
    };

    private static string SortTitle(FakeTitle t) => t.Title.ToLowerInvariant().Replace("the ", "");

    private static void MapPlex(WebApplication app, FakeLibrary library)
    {
        var api = app.MapGroup("/plex").RequireHeader("X-Plex-Token");
        api.MapGet("/", () => new { MediaContainer = new { friendlyName = "Demo", version = "1.42.0" } });
        api.MapGet("/library/sections", () => new { MediaContainer = new { Directory = new[] { new { key = "1", type = "movie" }, new { key = "2", type = "show" } } } });
        api.MapGet("/library/sections/{key}/all", (string key) => new
        {
            MediaContainer = new
            {
                Metadata = library.Titles.Where(t => t.IsMovie == (key == "1")).Select(t => new
                {
                    ratingKey = t.RatingKey.ToString(), title = t.Title, year = t.Year, addedAt = new DateTimeOffset(t.AddedAt).ToUnixTimeSeconds(), Guid = new[] { new { id = $"{(t.IsMovie ? "tmdb" : "tvdb")}://{t.DatabaseId}" } }
                })
            }
        });
    }

    private static void MapTautulli(WebApplication app, FakeLibrary library) => app.MapGet("/tautulli/api/v2", (string? apikey, string cmd, int? start, int? length, DateTime? after) =>
    {
        object Answer(string result, string? message, object? data) => new { response = new { result, message, data } };
        if (apikey != Secret) return Answer("error", "Invalid apikey", null);
        if (cmd == "get_tautulli_info") return Answer("success", null, new { tautulli_version = "v2.16.0" });

        var rows = library.Plays.Where(p => after is null || p.StoppedAt >= after).OrderBy(p => p.StoppedAt).Skip(start ?? 0).Take(length ?? 25).Select(p => new
        {
            row_id = p.Id, media_type = p.Title.IsMovie ? "movie" : "episode", friendly_name = p.User, user = AccountName(p.User), stopped = new DateTimeOffset(p.StoppedAt).ToUnixTimeSeconds(), play_duration = p.Seconds,
            percent_complete = p.Percent, watched_status = p.Percent >= 85 ? 1 : 0, year = p.Title.Year,
            rating_key = p.Title.IsMovie ? p.Title.RatingKey : p.Title.RatingKey * 1000 + p.Season * 100 + p.Episode, title = p.Title.IsMovie ? p.Title.Title : $"Part {p.Episode}",
            // The real one sends empty texts for values that don't apply.
            grandparent_rating_key = p.Title.IsMovie ? (object)"" : p.Title.RatingKey, grandparent_title = p.Title.IsMovie ? "" : p.Title.Title,
            parent_media_index = p.Title.IsMovie ? (object)"" : p.Season, media_index = p.Title.IsMovie ? (object)"" : p.Episode
        });
        return Answer("success", null, new { data = rows });
    });

    private static void MapSeerr(WebApplication app, FakeLibrary library)
    {
        var api = app.MapGroup("/seerr/api/v1").RequireHeader("X-Api-Key");
        api.MapGet("/settings/about", () => new { version = "3.0.0" });
        api.MapGet("/request", (int take, int skip) => new
        {
            results = library.Requests.Skip(skip).Take(take).Select(r => new
            {
                createdAt = r.CreatedAt, requestedBy = new { displayName = AccountName(r.User), plexUsername = AccountName(r.User) },
                media = new { mediaType = r.Title.IsMovie ? "movie" : "tv", tmdbId = r.Title.IsMovie ? r.Title.DatabaseId : (int?)null, tvdbId = r.Title.IsMovie ? (int?)null : r.Title.DatabaseId }
            })
        });
    }

    /// <summary>Tautulli shows a friendly name, but Seerr shows the name of the account.</summary>
    private static string AccountName(string person) => person.ToLowerInvariant() + "_plex";

    private static void MapDownloadClients(WebApplication app)
    {
        app.MapPost("/qbittorrent/api/v2/auth/login", async (HttpContext http) =>
        {
            var form = await http.Request.ReadFormAsync();
            if (form["username"] != Secret || form["password"] != Secret) return "Fails.";
            http.Response.Cookies.Append("SID", Secret);
            return "Ok.";
        });
        app.MapGet("/qbittorrent/api/v2/app/version", (HttpContext http) => http.Request.Cookies["SID"] == Secret ? Results.Text("v5.1.0") : Results.StatusCode(403));

        var login = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Secret}:{Secret}"));
        app.MapGet("/nzbget/jsonrpc/version", (HttpContext http) => http.Request.Headers.Authorization == login ? Results.Json(new { version = "1.1", result = "25.0" }) : Results.Unauthorized());
    }

    private static RouteGroupBuilder RequireHeader(this RouteGroupBuilder group, string header)
    {
        group.AddEndpointFilter(async (context, next) => context.HttpContext.Request.Headers[header] == Secret ? await next(context) : Results.Unauthorized());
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
