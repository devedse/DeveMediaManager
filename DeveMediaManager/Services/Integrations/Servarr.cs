using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

/// <summary>What Sonarr and Radarr have in common: they share most of their API.</summary>
public abstract class ServarrIntegration(ServiceHttp http) : ILibrarySource
{
    public abstract ServiceDefinition Definition { get; }
    public abstract MediaKind Kind { get; }

    public abstract Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct);

    public async Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var status = await GetAsync(service, "/api/v3/system/status", ct);
        var app = status.Text("appName") ?? throw ServiceHttp.NotTheService(service);
        if (!app.Equals(Definition.Name, StringComparison.OrdinalIgnoreCase)) throw new ServiceException($"This is the address of {app}, not of {Definition.Name}.");
        return $"{app} {status.Text("version")}";
    }

    public Task<HttpResponseMessage> GetPosterAsync(ServiceEndpoint service, int externalId, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ServiceHttp.BuildUri(service, $"/api/v3/mediacover/{externalId}/poster-250.jpg"));
        request.Headers.Add("X-Api-Key", service.ApiKey);
        return http.SendAsync(service, request, ct);
    }

    protected Task<JsonElement> GetAsync(ServiceEndpoint service, string path, CancellationToken ct) =>
        http.GetJsonAsync(service, path, ct, headers => headers.Add("X-Api-Key", service.ApiKey));
}

public sealed class RadarrIntegration(ServiceHttp http) : ServarrIntegration(http)
{
    public override ServiceDefinition Definition { get; } = new("radarr", "Radarr", ServiceGroups.Library,
        "Your movies and how much space they take.", CredentialKind.ApiKey, "http://192.168.1.10:7878", "Radarr > Settings > General > API Key");

    public override MediaKind Kind => MediaKind.Movie;

    public override async Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var movies = await GetAsync(service, "/api/v3/movie", ct);
        return ((JsonElement?)movies).Items().Select(movie =>
        {
            var file = movie.Get("movieFile") ?? default;
            var title = movie.Text("title") ?? "Unknown";
            return new LibraryEntry(movie.Int("id") ?? 0, title, movie.Text("sortTitle") ?? title, movie.Id("year"), movie.Id("tmdbId"), null, movie.Text("imdbId"),
                movie.Text("path"), file.Get("quality")?.Get("quality")?.Text("name"), null, movie.Long("sizeOnDisk"),
                file.Date("dateAdded") ?? movie.Date("added"), 0, 0, []);
        }).ToList();
    }
}

public sealed class SonarrIntegration(ServiceHttp http) : ServarrIntegration(http)
{
    public override ServiceDefinition Definition { get; } = new("sonarr", "Sonarr", ServiceGroups.Library,
        "Your series and how much space every season takes.", CredentialKind.ApiKey, "http://192.168.1.10:8989", "Sonarr > Settings > General > API Key");

    public override MediaKind Kind => MediaKind.Series;

    public override async Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var series = await GetAsync(service, "/api/v3/series", ct);
        return ((JsonElement?)series).Items().Select(show =>
        {
            var statistics = show.Get("statistics") ?? default;
            var title = show.Text("title") ?? "Unknown";
            var seasons = show.Get("seasons").Items().Select(season =>
            {
                var numbers = season.Get("statistics") ?? default;
                return new LibrarySeason(season.Int("seasonNumber") ?? 0, numbers.Long("sizeOnDisk"), numbers.Int("totalEpisodeCount") ?? 0, numbers.Int("episodeFileCount") ?? 0);
            }).ToList();
            return new LibraryEntry(show.Int("id") ?? 0, title, show.Text("sortTitle") ?? title, show.Id("year"), show.Id("tmdbId"), show.Id("tvdbId"), show.Text("imdbId"),
                show.Text("path"), null, show.Text("status"), statistics.Long("sizeOnDisk"), show.Date("added"),
                statistics.Int("totalEpisodeCount") ?? 0, statistics.Int("episodeFileCount") ?? 0, seasons);
        }).ToList();
    }
}
