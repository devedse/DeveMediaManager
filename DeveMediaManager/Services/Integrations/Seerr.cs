using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

/// <summary>Seerr, and Overseerr and Jellyseerr before it: they share the same API.</summary>
public sealed class SeerrIntegration(ServiceHttp http) : IRequestSource
{
    private const int PageSize = 100;

    public ServiceDefinition Definition { get; } = new("seerr", "Seerr", ServiceGroups.Requests,
        "Who requested what. Overseerr and Jellyseerr work too.", CredentialKind.ApiKey, "http://192.168.1.10:5055", "Seerr > Settings > General > API Key");

    public async Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var about = await GetAsync(service, "/api/v1/settings/about", ct);
        return $"Seerr {about.Text("version") ?? throw ServiceHttp.NotTheService(service)}";
    }

    public async Task<IReadOnlyList<RequestEntry>> GetRequestsAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var requests = new List<RequestEntry>();
        for (var skip = 0; ; skip += PageSize)
        {
            var rows = (await GetAsync(service, $"/api/v1/request?take={PageSize}&skip={skip}&filter=all", ct)).Get("results").Items().ToList();
            foreach (var row in rows)
            {
                if (row.Get("media") is not { } media || row.Date("createdAt") is not { } requestedAt) continue;
                var user = row.Get("requestedBy") ?? default;
                requests.Add(new RequestEntry(media.Text("mediaType") == "movie" ? MediaKind.Movie : MediaKind.Series, media.Id("tmdbId"), media.Id("tvdbId"),
                    user.Text("displayName") ?? user.Text("plexUsername") ?? user.Text("username") ?? user.Text("email") ?? "Unknown", user.Text("plexUsername"), requestedAt));
            }

            if (rows.Count < PageSize) return requests;
        }
    }

    private Task<System.Text.Json.JsonElement> GetAsync(ServiceEndpoint service, string path, CancellationToken ct) =>
        http.GetJsonAsync(service, path, ct, headers => headers.Add("X-Api-Key", service.ApiKey));
}
