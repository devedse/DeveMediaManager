using DeveMediaManager.Data;

namespace DeveMediaManager.Services;

public enum CredentialKind
{
    ApiKey,
    Token,
    Login
}

/// <summary>Describes a kind of service. The Services page is built from this, so a new service needs no UI changes.</summary>
/// <param name="Key">Stored in the database, so it must never change.</param>
/// <param name="KeyHelp">Where to find the API key or token.</param>
public record ServiceDefinition(string Key, string Name, string Group, string Description, CredentialKind Credentials, string UrlExample, string? KeyHelp = null);

/// <summary>A configured service with its credentials decrypted. Never send this to the browser.</summary>
public record ServiceEndpoint(int Id, string Type, string Name, string Url, string? ApiKey, string? Username, string? Password);

/// <summary>
/// A kind of service the app can connect to. To add one, implement this together with the source interfaces below for
/// what it can provide, and register it in <see cref="ServiceRegistration"/>.
/// </summary>
public interface IServiceIntegration
{
    ServiceDefinition Definition { get; }

    /// <summary>Checks the address and the credentials. Returns what answered, e.g. "Sonarr 4.0.1".</summary>
    /// <exception cref="ServiceException">With a message for the user when it does not work.</exception>
    Task<string> TestAsync(ServiceEndpoint service, CancellationToken ct);
}

/// <summary>Knows which movies or series exist and how big they are.</summary>
public interface ILibrarySource : IServiceIntegration
{
    MediaKind Kind { get; }
    Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct);
    Task<HttpResponseMessage> GetPosterAsync(ServiceEndpoint service, int externalId, CancellationToken ct);
}

/// <summary>Links the media server's own ids, which the watch history uses, to the ids of movie and TV databases.</summary>
public interface IMediaServer : IServiceIntegration
{
    Task<IReadOnlyList<MediaServerEntry>> GetItemsAsync(ServiceEndpoint service, CancellationToken ct);
}

/// <summary>Knows who watched what and when.</summary>
public interface IWatchHistorySource : IServiceIntegration
{
    /// <param name="since">Only plays from this moment on; null for everything.</param>
    Task<IReadOnlyList<PlayEntry>> GetPlaysAsync(ServiceEndpoint service, DateTime? since, CancellationToken ct);
}

/// <summary>Knows who asked for what.</summary>
public interface IRequestSource : IServiceIntegration
{
    Task<IReadOnlyList<RequestEntry>> GetRequestsAsync(ServiceEndpoint service, CancellationToken ct);
}

public record LibraryEntry(int ExternalId, string Title, string SortTitle, int? Year, int? TmdbId, int? TvdbId, string? ImdbId, string? Path,
    string? Quality, string? Status, long SizeBytes, DateTime? AddedAt, int EpisodeCount, int EpisodeFileCount, IReadOnlyList<LibrarySeason> Seasons);

public record LibrarySeason(int SeasonNumber, long SizeBytes, int EpisodeCount, int EpisodeFileCount);

public record MediaServerEntry(MediaKind Kind, string RatingKey, string Title, int? Year, int? TmdbId, int? TvdbId, string? ImdbId, DateTime? AddedAt);

/// <param name="UserName">How this service shows the person.</param>
/// <param name="AccountName">The account in the media server, which connects the person to other services.</param>
public record PlayEntry(long ExternalId, MediaKind Kind, string? RatingKey, string Title, int? Year, int? SeasonNumber, int? EpisodeNumber,
    string? EpisodeTitle, string UserName, string? AccountName, DateTime WatchedAt, int DurationSeconds, int PercentComplete, bool Completed);

public record RequestEntry(MediaKind Kind, int? TmdbId, int? TvdbId, string UserName, string? AccountName, DateTime RequestedAt);

/// <summary>A problem with a service, described for the user.</summary>
public class ServiceException(string message, Exception? inner = null) : Exception(message, inner);
