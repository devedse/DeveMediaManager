using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;

namespace DeveMediaManager.Services;

/// <summary>Calls services and turns everything that can go wrong into a message the user can act on.</summary>
public sealed class ServiceHttp(IHttpClientFactory clients)
{
    public const string Client = "service";

    /// <summary>For services where the user chose to accept any certificate.</summary>
    public const string ClientForAnyCertificate = "service-any-certificate";

    public async Task<JsonElement> GetJsonAsync(ServiceEndpoint service, string path, CancellationToken ct, Action<HttpRequestHeaders>? headers = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(service, path));
        return await SendJsonAsync(service, request, ct, headers);
    }

    public async Task<JsonElement> SendJsonAsync(ServiceEndpoint service, HttpRequestMessage request, CancellationToken ct, Action<HttpRequestHeaders>? headers = null)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        headers?.Invoke(request.Headers);
        using var response = await SendAsync(service, request, ct);
        try
        {
            return await JsonSerializer.DeserializeAsync<JsonElement>(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (JsonException ex)
        {
            throw NotTheService(service, ex);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new ServiceException(ServiceProblem.Unreachable, $"{service.Name} stopped halfway through its answer.", ex);
        }
    }

    /// <summary>Sends a request and throws a <see cref="ServiceException"/> unless it succeeds.</summary>
    public async Task<HttpResponseMessage> SendAsync(ServiceEndpoint service, HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await clients.CreateClient(service.AcceptAnyCertificate ? ClientForAnyCertificate : Client).SendAsync(request, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && IsUntrustedCertificate(ex))
        {
            throw new ServiceException(ServiceProblem.UntrustedCertificate, $"{service.Name} uses a certificate that isn't trusted, such as a self-signed one. If this is your own server, you can choose to accept it.", ex);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && Describe(ex) is { } problem)
        {
            throw new ServiceException(ServiceProblem.Unreachable, $"{service.Name} can't be reached: {problem}", ex);
        }

        if (response.IsSuccessStatusCode) return response;

        using (response)
        {
            var status = response.StatusCode;
            var refusal = status is HttpStatusCode.Forbidden && response.Content.Headers.ContentLength is < 1000 ? await response.Content.ReadAsStringAsync(ct) : null;
            throw status switch
            {
                >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => Moved(service, request.RequestUri!, response.Headers.Location),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ServiceException(ServiceProblem.Refused, service.ApiKey is null
                    ? $"{service.Name} did not accept the username and password."
                    : $"{service.Name} did not accept the key. Check that it is copied completely.") { Answer = refusal },
                HttpStatusCode.NotFound => NotTheService(service, status: status),
                HttpStatusCode.TooManyRequests => new ServiceException(ServiceProblem.BadAnswer, $"{service.Name} says it gets too many requests. Try again later."),
                HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
                    new ServiceException(ServiceProblem.Unreachable, $"{service.Name} isn't available right now ({(int)status}). It may still be starting.") { Status = status },
                >= HttpStatusCode.InternalServerError => new ServiceException(ServiceProblem.BadAnswer, $"{service.Name} answered with an error ({(int)status}). Check its own logs.") { Status = status },
                _ => new ServiceException(ServiceProblem.BadAnswer, $"{service.Name} answered with an unexpected status ({(int)status}).") { Status = status }
            };
        }
    }

    /// <summary>For changes, of which only it matters that they worked.</summary>
    public async Task ChangeAsync(ServiceEndpoint service, HttpMethod method, string path, CancellationToken ct, Action<HttpRequestHeaders>? headers = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, BuildUri(service, path)) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        headers?.Invoke(request.Headers);
        using var response = await SendAsync(service, request, ct);
    }

    /// <summary>
    /// What a service says itself, without the key or password that it got from us. Some repeat the whole address when
    /// something is wrong with it, and what they say ends up on the page and in the activity.
    /// </summary>
    public static string? Hide(ServiceEndpoint service, string? text)
    {
        var secrets = new[] { service.ApiKey, service.Password, service.Password is null ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes($"{service.Username}:{service.Password}")) }.Where(secret => !string.IsNullOrEmpty(secret));
        foreach (var secret in secrets.SelectMany(secret => new[] { secret!, Uri.EscapeDataString(secret!), WebUtility.UrlEncode(secret!), WebUtility.HtmlEncode(secret!) }).Distinct().OrderByDescending(secret => secret.Length))
            text = text?.Replace(secret, "(hidden)", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    public static Uri BuildUri(ServiceEndpoint service, string path) => new(service.Url.TrimEnd('/') + path);

    public static ServiceException NotTheService(ServiceEndpoint service, Exception? inner = null, HttpStatusCode? status = null) =>
        new(ServiceProblem.WrongAddress, $"Something answered at this address, but it isn't {service.Name}. Check the port, and the base path if you use one.", inner) { Status = status };

    /// <summary>For an answer that lacks what must be in it. Reading it as "nothing there" would make everything seem gone.</summary>
    public static ServiceException Unexpected(ServiceEndpoint service, string what) =>
        new(ServiceProblem.BadAnswer, $"{service.Name} answered, but without the {what}. It may still be starting.");

    public static ServiceException Incomplete(ServiceEndpoint service, string what, int received, int total) =>
        new(ServiceProblem.BadAnswer, string.Create(CultureInfo.InvariantCulture, $"{service.Name} has {total:N0} {what}, but only sent {received:N0}."));

    /// <summary>
    /// Redirects are not followed, because the key would go along to wherever they point. Mostly the base path is missing:
    /// /api/x is then sent on to /sonarr/api/x, and what comes before the original path is the address to use.
    /// </summary>
    private static ServiceException Moved(ServiceEndpoint service, Uri requested, Uri? location)
    {
        var target = location is null ? null : new Uri(requested, location);
        if (target is null || target.Scheme is not ("http" or "https")) return NotTheService(service);

        var path = requested.AbsolutePath[(new Uri(service.Url).AbsolutePath.TrimEnd('/').Length)..];
        var suggestion = target.AbsolutePath.EndsWith(path, StringComparison.OrdinalIgnoreCase)
            ? target.GetLeftPart(UriPartial.Authority) + target.AbsolutePath[..^path.Length]
            : null;
        return suggestion is null || suggestion.TrimEnd('/') == service.Url.TrimEnd('/')
            ? new ServiceException(ServiceProblem.Moved, $"This address sends us on to {target.GetLeftPart(UriPartial.Path)}, which looks like a login page or another website. Use an address that goes straight to {service.Name}.")
            : new ServiceException(ServiceProblem.Moved, $"{service.Name} is at {suggestion}.") { SuggestedUrl = suggestion };
    }

    private static bool IsUntrustedCertificate(Exception? ex) => ex is not null && (ex is UntrustedCertificateException || IsUntrustedCertificate(ex.InnerException));

    private static string? Describe(Exception ex) => ex switch
    {
        HttpRequestException { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } } => "nothing is listening on that address and port.",
        HttpRequestException { InnerException: SocketException { SocketErrorCode: SocketError.HostUnreachable or SocketError.NetworkUnreachable } } => "there is no route to that address.",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "that host name doesn't exist.",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "the secure connection failed. Try http:// instead of https://.",
        HttpRequestException => "the connection failed.",
        OperationCanceledException or TimeoutException => "it took too long to answer.",
        Polly.ExecutionRejectedException => "it took too long to answer, or failed too often.",
        _ => null
    };
}

/// <summary>Nobody that this computer trusts has signed the certificate, or it is for another address.</summary>
internal sealed class UntrustedCertificateException() : AuthenticationException("The certificate isn't trusted.");

/// <summary>Reads JSON of services that don't always use the same type for a value: 5, "5", "" and null all occur.</summary>
internal static class JsonExtensions
{
    public static JsonElement? Get(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>The items of a list, or nothing when there is no list. Use <see cref="List"/> when it must be there.</summary>
    public static IEnumerable<JsonElement> Items(this JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>The items of a list that must be there.</summary>
    public static IReadOnlyList<JsonElement> List(this JsonElement? element, ServiceEndpoint service, string what) =>
        element is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().ToList() : throw ServiceHttp.Unexpected(service, what);

    public static string? Text(this JsonElement element, string name) => element.Get(name) switch
    {
        { ValueKind: JsonValueKind.String } value => string.IsNullOrWhiteSpace(value.GetString()) ? null : value.GetString(),
        { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
        _ => null
    };

    public static List<string> Texts(this JsonElement element, string name) =>
        element.Get(name).Items().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Where(text => text.Length > 0).ToList();

    public static double? Number(this JsonElement element, string name) =>
        double.TryParse(element.Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    public static int? Int(this JsonElement element, string name) => (int?)element.Number(name);

    public static long Long(this JsonElement element, string name) => (long)(element.Number(name) ?? 0);

    public static bool? Bool(this JsonElement element, string name) => element.Get(name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.Number } value => value.GetRawText() != "0",
        _ => null
    };

    /// <summary>Database ids: 0 means that there is none.</summary>
    public static int? Id(this JsonElement element, string name) => element.Int(name) is > 0 and var id ? id : null;

    /// <summary>ISO dates. Sonarr and Radarr use the year 1 for "never".</summary>
    public static DateTime? Date(this JsonElement element, string name) =>
        DateTimeOffset.TryParse(element.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) && date.Year > 1 ? date.UtcDateTime : null;

    public static DateTime? UnixDate(this JsonElement element, string name) =>
        element.Long(name) is > 0 and var seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
}
