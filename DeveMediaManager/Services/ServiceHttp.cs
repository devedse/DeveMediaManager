using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace DeveMediaManager.Services;

/// <summary>Calls services and turns everything that can go wrong into a message the user can act on.</summary>
public sealed class ServiceHttp(HttpClient http)
{
    public async Task<JsonElement> GetJsonAsync(ServiceEndpoint service, string path, CancellationToken ct, Action<HttpRequestHeaders>? headers = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(service, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        headers?.Invoke(request.Headers);
        using var response = await SendAsync(service, request, ct);
        try
        {
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw NotTheService(service, ex);
        }
    }

    /// <summary>Sends a request and throws a <see cref="ServiceException"/> unless it succeeds.</summary>
    public async Task<HttpResponseMessage> SendAsync(ServiceEndpoint service, HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && Describe(ex) is { } problem)
        {
            throw new ServiceException($"{service.Name} can't be reached: {problem}", ex);
        }

        if (response.IsSuccessStatusCode) return response;

        var status = response.StatusCode;
        response.Dispose();
        throw status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ServiceException(service.ApiKey is null
                ? $"{service.Name} did not accept the username and password."
                : $"{service.Name} did not accept the key. Check that it is copied completely."),
            HttpStatusCode.NotFound => NotTheService(service),
            >= HttpStatusCode.InternalServerError => new ServiceException($"{service.Name} answered with an error ({(int)status}). Check its own logs."),
            _ => new ServiceException($"{service.Name} answered with an unexpected status ({(int)status}).")
        };
    }

    public static Uri BuildUri(ServiceEndpoint service, string path) => new(service.Url.TrimEnd('/') + path);

    public static ServiceException NotTheService(ServiceEndpoint service, Exception? inner = null) =>
        new($"Something answered at this address, but it isn't {service.Name}. Check the port, and the base path if you use one.", inner);

    private static string? Describe(Exception ex) => ex switch
    {
        HttpRequestException { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } } => "nothing is listening on that address and port.",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "that host name doesn't exist.",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => "the secure connection failed. Try http:// instead of https://, or check the certificate.",
        HttpRequestException => "the connection failed.",
        OperationCanceledException or TimeoutException => "it took too long to answer.",
        Polly.ExecutionRejectedException => "it took too long to answer, or failed too often.",
        _ => null
    };
}

/// <summary>Reads JSON of services that don't always use the same type for a value: 5, "5", "" and null all occur.</summary>
internal static class JsonExtensions
{
    public static JsonElement? Get(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    public static IEnumerable<JsonElement> Items(this JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    public static string? Text(this JsonElement element, string name) => element.Get(name) switch
    {
        { ValueKind: JsonValueKind.String } value => string.IsNullOrWhiteSpace(value.GetString()) ? null : value.GetString(),
        { ValueKind: JsonValueKind.Number } value => value.GetRawText(),
        _ => null
    };

    public static double? Number(this JsonElement element, string name) =>
        double.TryParse(element.Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    public static int? Int(this JsonElement element, string name) => (int?)element.Number(name);

    public static long Long(this JsonElement element, string name) => (long)(element.Number(name) ?? 0);

    /// <summary>Database ids: 0 means that there is none.</summary>
    public static int? Id(this JsonElement element, string name) => element.Int(name) is > 0 and var id ? id : null;

    /// <summary>ISO dates. Sonarr and Radarr use the year 1 for "never".</summary>
    public static DateTime? Date(this JsonElement element, string name) =>
        DateTimeOffset.TryParse(element.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) && date.Year > 1970 ? date.UtcDateTime : null;

    public static DateTime? UnixDate(this JsonElement element, string name) =>
        element.Long(name) is > 0 and var seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
}
