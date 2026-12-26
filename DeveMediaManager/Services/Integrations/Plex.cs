using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

public sealed class PlexIntegration(ServiceHttp http) : IMediaServer
{
    public ServiceDefinition Definition { get; } = new("plex", "Plex", ServiceGroups.MediaServer,
        "Links the watch history to your movies and series.", CredentialKind.Token, "http://192.168.1.10:32400",
        "In Plex Web: open any item > ... > Get Info > View XML. The token is at the end of the address, after X-Plex-Token=");

    public async Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var server = await GetAsync(service, "/", ct);
        return $"Plex {server.Text("version") ?? throw ServiceHttp.NotTheService(service)} ({server.Text("friendlyName")})";
    }

    public async Task<IReadOnlyList<MediaServerEntry>> GetItemsAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var items = new List<MediaServerEntry>();
        foreach (var section in (await GetAsync(service, "/library/sections", ct)).Get("Directory").Items())
        {
            MediaKind? kind = section.Text("type") switch { "movie" => MediaKind.Movie, "show" => MediaKind.Series, _ => null };
            if (kind is null) continue;

            var content = await GetAsync(service, $"/library/sections/{section.Text("key")}/all?includeGuids=1", ct);
            foreach (var item in content.Get("Metadata").Items())
            {
                var ids = item.Get("Guid").Items().Select(guid => guid.Text("id")?.Split("://")).Where(parts => parts is { Length: 2 })
                    .GroupBy(parts => parts![0]).ToDictionary(group => group.Key, group => group.First()![1]);
                items.Add(new MediaServerEntry(kind.Value, item.Text("ratingKey") ?? "", item.Text("title") ?? "", item.Id("year"),
                    ParseId(ids, "tmdb"), ParseId(ids, "tvdb"), ids.GetValueOrDefault("imdb"), item.UnixDate("addedAt")));
            }
        }

        return items;
    }

    private static int? ParseId(Dictionary<string, string> ids, string key) => int.TryParse(ids.GetValueOrDefault(key), out var id) ? id : null;

    private async Task<JsonElement> GetAsync(ServiceEndpoint service, string path, CancellationToken ct) =>
        (await http.GetJsonAsync(service, path, ct, headers => headers.Add("X-Plex-Token", service.ApiKey))).Get("MediaContainer") ?? throw ServiceHttp.NotTheService(service);
}
