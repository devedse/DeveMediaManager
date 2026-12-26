using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

/// <summary>What Sonarr and Radarr have in common: they share most of their API.</summary>
public abstract class ServarrIntegration(ServiceHttp http) : ILibrarySource
{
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

    public override async Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var tags = await GetTagsAsync(service, ct);
        return (await GetListAsync(service, "/api/v3/movie", "list of movies", ct)).Select(movie => Parse(movie, tags)).ToList();
    }

    public override Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, int externalId, CancellationToken ct) => throw new NotSupportedException("Movies have no episodes.");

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
                return new EpisodeFile(episode.Int("seasonNumber") ?? 0, episode.Int("episodeNumber") ?? 0, index == 0 ? file.Long("size") : 0, file.Text("path"), quality, resolution, codec, languages);
            })).ToList();
    }
}
