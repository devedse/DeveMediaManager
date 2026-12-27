using System.Net;
using System.Text.Json;
using DeveMediaManager.Data;

namespace DeveMediaManager.Services.Integrations;

/// <summary>Seerr, and Overseerr and Jellyseerr before it: they share the same API.</summary>
public sealed class SeerrIntegration(ServiceHttp http) : IRequestSource
{
    private const int PageSize = 100;
    private const int Declined = 3;

    public ServiceDefinition Definition { get; } = new("seerr", "Seerr", ServiceGroups.Requests,
        "Who requested what, and when. Also works with Overseerr and Jellyseerr.", CredentialKind.ApiKey, 5055, "https://docs.seerr.dev",
        "/settings/main", "Settings → General → API Key");

    public async Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var about = await GetAsync(service, "/api/v1/settings/about", ct);
        return new ServiceInfo($"{service.Name} {about.Text("version") ?? throw ServiceHttp.NotTheService(service)}");
    }

    public async Task<IReadOnlyList<RequestEntry>> GetRequestsAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct)
    {
        var requests = new Dictionary<int, JsonElement>();
        for (var skip = 0; ;)
        {
            var page = await GetAsync(service, $"/api/v1/request?take={PageSize}&skip={skip}&filter=all&sort=added", ct);
            var rows = page.Get("results").List(service, "list of requests");
            if (page.Get("pageInfo")?.Int("results") is not { } total) throw ServiceHttp.Unexpected(service, "number of requests");
            foreach (var row in rows) requests[row.Id("id") ?? throw ServiceHttp.Unexpected(service, "ids of the requests")] = row;

            skip += rows.Count;
            if (rows.Count > 0 && skip < total) continue;
            if (requests.Count < total) throw ServiceHttp.Incomplete(service, "requests", requests.Count, total);
            return requests.Values.Select(Parse).OfType<RequestEntry>().Where(request => kinds.Contains(request.Kind)).ToList();
        }
    }

    /// <summary>Returns null for a request that was declined: that one had no part in the title being here.</summary>
    internal static RequestEntry? Parse(JsonElement row)
    {
        if (row.Int("status") == Declined || row.Get("media") is not { } media || row.Date("createdAt") is not { } requestedAt) return null;

        var user = row.Get("requestedBy") ?? default;
        // What someone chose in Seerr itself comes first; the email address is only the last resort.
        var name = user.Text("displayName") ?? user.Text("username") ?? user.Text("plexUsername") ?? user.Text("jellyfinUsername") ?? user.Text("email")?.Split('@')[0] ?? "Unknown";
        var isMovie = (row.Text("type") ?? media.Text("mediaType")) == "movie";
        return new RequestEntry(isMovie ? MediaKind.Movie : MediaKind.Series, media.Id("tmdbId"), media.Id("tvdbId"), requestedAt,
            isMovie ? [] : row.Get("seasons").Items().Where(season => season.Int("status") != Declined).Select(season => season.Int("seasonNumber")).OfType<int>().Distinct().Order().ToList(),
            name, user.Long("plexId") is > 0 and var account ? account : null, user.Text("plexUsername")) { ExternalId = row.Id("id"), ExternalMediaId = media.Id("id") };
    }

    public async Task ForgetTitleAsync(ServiceEndpoint service, int mediaId, CancellationToken ct)
    {
        try
        {
            await http.ChangeAsync(service, HttpMethod.Delete, $"/api/v1/media/{mediaId}", ct, headers => headers.Add("X-Api-Key", service.ApiKey));
        }
        catch (ServiceException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            await TestAsync(service, ct); // It is forgotten already, unless this isn't Seerr at all.
        }
    }

    public Task CheckAvailabilityAsync(ServiceEndpoint service, CancellationToken ct) =>
        http.ChangeAsync(service, HttpMethod.Post, "/api/v1/settings/jobs/availability-sync/run", ct, headers => headers.Add("X-Api-Key", service.ApiKey));

    private Task<JsonElement> GetAsync(ServiceEndpoint service, string path, CancellationToken ct) =>
        http.GetJsonAsync(service, path, ct, headers => headers.Add("X-Api-Key", service.ApiKey));
}
