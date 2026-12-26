using System.Diagnostics;
using System.Net;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services.PlexAccount;

public record PlexPin(long Id, string Code);

/// <summary>A Plex server of the account that signed in, with the addresses that answer, the best one first.</summary>
public record PlexServer(string Id, string Name, string? Version, DateTime? LastSeenAt, IReadOnlyList<PlexAddress> Addresses);

public enum PlexAddressKind { Local, LocalSecure, Remote, Relay }

public record PlexAddress(string Url, PlexAddressKind Kind, int Milliseconds);

/// <summary>Talks to plex.tv, where Plex accounts live: signing in, and finding the servers of an account.</summary>
public sealed class PlexTvClient(ServiceHttp http, IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration)
{
    private const string Product = "DeveMediaManager";
    private const string ClientIdSetting = "PlexClientIdentifier";
    private static readonly TimeSpan AddressTimeout = TimeSpan.FromSeconds(5);

    private readonly ServiceEndpoint _plexTv = new(0, "plex", "plex.tv", configuration["PlexTv:ApiUrl"] ?? "https://plex.tv", null, null, null);
    private readonly string _signInUrl = configuration["PlexTv:SignInUrl"] ?? "https://app.plex.tv/auth";

    /// <summary>Starts a sign-in. The user finishes it at the returned address, at plex.tv itself.</summary>
    public async Task<(PlexPin Pin, string Url)> StartSignInAsync(CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Post, "/api/v2/pins?strong=true", null, ct);
        var pin = await http.SendJsonAsync(_plexTv, request, ct);
        if (pin.Text("code") is not { } code || pin.Long("id") is not (> 0 and var id)) throw ServiceHttp.Unexpected(_plexTv, "code to sign in with");
        var query = $"clientID={Uri.EscapeDataString(await GetClientIdAsync(ct))}&code={Uri.EscapeDataString(code)}&context%5Bdevice%5D%5Bproduct%5D={Product}";
        return (new PlexPin(id, code), $"{_signInUrl}#?{query}");
    }

    /// <summary>Returns the token once the user has signed in, and null until then.</summary>
    public async Task<string?> FindTokenAsync(PlexPin pin, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, $"/api/v2/pins/{pin.Id}?code={Uri.EscapeDataString(pin.Code)}", null, ct);
        return (await http.SendJsonAsync(_plexTv, request, ct)).Text("authToken");
    }

    /// <summary>
    /// The servers that this account owns; on those of someone else it can't see who watched what. Every address is tried
    /// from here, because what works for a browser doesn't have to work from inside a container. Servers that answer come
    /// first: Plex also keeps old installations in the account, often with the same name as the one that replaced them.
    /// </summary>
    public async Task<IReadOnlyList<PlexServer>> GetServersAsync(string token, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, "/api/v2/resources?includeHttps=1&includeRelay=1", token, ct);
        var resources = ((JsonElement?)await http.SendJsonAsync(_plexTv, request, ct)).List(_plexTv, "list of servers");
        var servers = resources.Where(resource => resource.Text("provides")?.Split(',').Contains("server") == true && resource.Bool("owned") == true && resource.Text("clientIdentifier") is not null);
        var found = await Task.WhenAll(servers.Select(async server =>
        {
            var id = server.Text("clientIdentifier")!;
            var tested = await Task.WhenAll(Candidates(server).Select(candidate => TryAsync(candidate.Url, candidate.Kind, id, ct)));
            return new PlexServer(id, server.Text("name") ?? "Plex", server.Text("productVersion")?.Split('-')[0], server.Date("lastSeenAt"),
                tested.OfType<PlexAddress>().OrderBy(address => address.Kind).ThenBy(address => address.Milliseconds).ToList());
        }));
        return found.OrderByDescending(server => server.Addresses.Count > 0).ThenByDescending(server => server.LastSeenAt).ToList();
    }

    /// <summary>Ends the sign-in, so the token stops working.</summary>
    public async Task SignOutAsync(string token, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Delete, "/api/v2/users/signout", token, ct);
        using var response = await http.SendAsync(_plexTv, request, ct);
    }

    /// <summary>
    /// The address without encryption is only used inside the local network. It is the better one there: the encrypted
    /// address needs plex.direct, which many routers refuse to look up.
    /// </summary>
    internal static IEnumerable<(string Url, PlexAddressKind Kind)> Candidates(JsonElement server)
    {
        foreach (var connection in server.Get("connections").Items())
        {
            var (isLocal, isRelay) = (connection.Bool("local") == true, connection.Bool("relay") == true);
            if (connection.Text("uri") is { } uri) yield return (uri.TrimEnd('/'), isRelay ? PlexAddressKind.Relay : isLocal ? PlexAddressKind.LocalSecure : PlexAddressKind.Remote);
            if (isLocal && !isRelay && connection.Text("address") is { } address && connection.Int("port") is { } port)
                yield return ($"http://{(address.Contains(':') ? $"[{address}]" : address)}:{port}", PlexAddressKind.Local);
        }
    }

    private async Task<PlexAddress?> TryAsync(string url, PlexAddressKind kind, string serverId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(AddressTimeout);
        var watch = Stopwatch.StartNew();
        try
        {
            var identity = await http.GetJsonAsync(new ServiceEndpoint(0, "plex", "Plex", url, null, null, null), "/identity", timeout.Token);
            // Another server can have taken over the address.
            return identity.Get("MediaContainer")?.Text("machineIdentifier") == serverId ? new PlexAddress(url, kind, (int)watch.ElapsedMilliseconds) : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is ServiceException or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<HttpRequestMessage> CreateRequestAsync(HttpMethod method, string path, string? token, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, ServiceHttp.BuildUri(_plexTv, path));
        request.Headers.Add("X-Plex-Product", Product);
        request.Headers.Add("X-Plex-Client-Identifier", await GetClientIdAsync(ct));
        if (token is not null) request.Headers.Add("X-Plex-Token", token);
        return request;
    }

    /// <summary>Plex wants every installation of an app to have its own id, which stays the same.</summary>
    private async Task<string> GetClientIdAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Settings.FindAsync([ClientIdSetting], ct) is { } stored) return stored.Value;
        var id = Guid.NewGuid().ToString();
        await db.SetSettingAsync(ClientIdSetting, id);
        return id;
    }
}
