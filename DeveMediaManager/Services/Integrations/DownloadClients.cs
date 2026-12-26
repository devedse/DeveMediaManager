using System.Net.Http.Headers;
using System.Text;

namespace DeveMediaManager.Services.Integrations;

public sealed class QBittorrentIntegration(ServiceHttp http) : IServiceIntegration
{
    public ServiceDefinition Definition { get; } = new("qbittorrent", "qBittorrent", ServiceGroups.Downloads,
        "Your torrents.", CredentialKind.Login, "http://192.168.1.10:8080");

    public async Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var cookies = await LoginAsync(service, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, ServiceHttp.BuildUri(service, "/api/v2/app/version"));
        request.Headers.Add("Cookie", cookies);
        using var response = await http.SendAsync(service, request, ct);
        var version = (await response.Content.ReadAsStringAsync(ct)).Trim();
        if (!version.StartsWith('v') || version.Length > 20) throw ServiceHttp.NotTheService(service);
        return $"qBittorrent {version[1..]}";
    }

    /// <summary>Returns the session cookie. It is empty when qBittorrent lets this address in without a login.</summary>
    private async Task<string> LoginAsync(ServiceEndpoint service, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ServiceHttp.BuildUri(service, "/api/v2/auth/login"));
        request.Headers.Referrer = new Uri(service.Url); // Its protection against cross-site requests requires this.
        request.Content = new FormUrlEncodedContent([new("username", service.Username ?? ""), new("password", service.Password ?? "")]);
        using var response = await http.SendAsync(service, request, ct);
        if ((await response.Content.ReadAsStringAsync(ct)).StartsWith("Fails", StringComparison.Ordinal)) throw new ServiceException($"{service.Name} did not accept the username and password.");
        return response.Headers.TryGetValues("Set-Cookie", out var cookies) ? string.Join("; ", cookies.Select(cookie => cookie.Split(';')[0])) : "";
    }
}

public sealed class NzbGetIntegration(ServiceHttp http) : IServiceIntegration
{
    public ServiceDefinition Definition { get; } = new("nzbget", "NZBGet", ServiceGroups.Downloads,
        "Your Usenet downloads.", CredentialKind.Login, "http://192.168.1.10:6789");

    public async Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct)
    {
        var login = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{service.Username}:{service.Password}"));
        var answer = await http.GetJsonAsync(service, "/jsonrpc/version", ct, headers => headers.Authorization = new AuthenticationHeaderValue("Basic", login));
        return $"NZBGet {answer.Text("result") ?? throw ServiceHttp.NotTheService(service)}";
    }
}
