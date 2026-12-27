using DeveMediaManager.Data;

namespace DeveMediaManager.Services;

public enum CredentialKind
{
    ApiKey,

    /// <summary>Sign in with a Plex account and choose the server, or enter an address and a token by hand.</summary>
    PlexSignIn,
    Login,

    /// <summary>A username and password, or an API key instead.</summary>
    LoginOrApiKey
}

/// <summary>Describes a kind of service. The Services pages are built from this, so a new service needs no UI changes.</summary>
/// <param name="Key">Stored in the database and used in the address of its page, so it must never change.</param>
/// <param name="Purpose">What it adds to this app.</param>
/// <param name="KeyPath">The page of the service that shows the API key, below its own address.</param>
/// <param name="KeyHelp">How to get to that page.</param>
/// <param name="DocsUrl">The documentation of the service itself.</param>
/// <param name="HasLibraries">Whether someone can choose which of its libraries this app looks at.</param>
public record ServiceDefinition(string Key, string Name, string Group, string Purpose, CredentialKind Credentials, int DefaultPort, string DocsUrl, string? KeyPath = null, string? KeyHelp = null, bool HasLibraries = false);

/// <summary>A configured service with its credentials decrypted. Never send this to the browser.</summary>
public record ServiceEndpoint(int Id, string Type, string Name, string Url, string? ApiKey, string? Username, string? Password, bool AcceptAnyCertificate = false, string? ServerId = null)
{
    /// <summary>True when the user asks for it, and false when the app does something by itself.</summary>
    public bool IsTriedByUser { get; init; }
}

/// <param name="Description">What answered, e.g. "Sonarr 4.0.1".</param>
/// <param name="ServerId">For a media server: its id, which stays the same when it moves to another address.</param>
public record ServiceInfo(string Description, string? ServerId = null);

/// <summary>
/// A kind of service the app can connect to. To add one, implement this together with the source interfaces below for
/// what it can provide, and register it in <see cref="ServiceRegistration"/>.
/// </summary>
public interface IServiceIntegration
{
    ServiceDefinition Definition { get; }

    /// <summary>Checks the address and the credentials.</summary>
    /// <exception cref="ServiceException">With a message for the user when it does not work.</exception>
    Task<ServiceInfo> TestAsync(ServiceEndpoint service, CancellationToken ct);
}

/// <summary>Has a poster for each of its titles.</summary>
public interface IPosterSource : IServiceIntegration
{
    Task<HttpResponseMessage> GetPosterAsync(ServiceEndpoint service, MediaItem item, CancellationToken ct);
}

/// <summary>A file of a title, with the path the service has for it.</summary>
public record TitleFile(string Path, long SizeBytes, int? SeasonNumber = null, DateTime? AddedAt = null);

/// <summary>What a service says right now about one title, to be sure that it is still the same one before it is removed.</summary>
/// <param name="Folder">For a service that removes a whole folder: which one that is.</param>
/// <param name="RecycleBin">Where the files go when they are removed. Null when they are really gone.</param>
public record TitleDetails(string Title, int? TmdbId, int? TvdbId, IReadOnlyList<TitleFile> Files, string? Folder = null, RecycleBin? RecycleBin = null);

/// <param name="Days">How long they stay there. 0 when nobody empties it.</param>
public record RecycleBin(string Path, int Days);

/// <summary>Can remove a title together with its files.</summary>
public interface ITitleRemover : IServiceIntegration
{
    /// <summary>Returns null when the service doesn't have it anymore.</summary>
    Task<TitleDetails?> FindTitleAsync(ServiceEndpoint service, MediaKind kind, int externalId, CancellationToken ct);

    Task RemoveTitleAsync(ServiceEndpoint service, MediaKind kind, int externalId, CancellationToken ct);

    /// <summary>Removes the files of some seasons, and makes sure that they are not downloaded again.</summary>
    /// <returns>The downloads of those seasons that still waited to be imported, and now will not be.</returns>
    Task<IReadOnlyList<string>> RemoveSeasonsAsync(ServiceEndpoint service, int externalId, IReadOnlySet<int> seasons, CancellationToken ct);
}

/// <summary>Knows which movies or series exist and how big they are.</summary>
/// <remarks>All sources return everything of the kinds that are turned on, or throw: a partial answer would look as if the rest is gone.</remarks>
public interface ILibrarySource : IPosterSource, ITitleRemover
{
    MediaKind Kind { get; }
    Task<IReadOnlyList<LibraryEntry>> GetLibraryAsync(ServiceEndpoint service, CancellationToken ct);

    /// <summary>The episodes of one series that are on disk. Only called for series.</summary>
    Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, int externalId, CancellationToken ct);

    /// <summary>The files that were taken over from downloads, the newest first.</summary>
    /// <param name="isKnown">Stops when it gets to one that is known already.</param>
    Task<IReadOnlyList<ImportEntry>> GetImportsAsync(ServiceEndpoint service, Func<long, DateTime, bool> isKnown, CancellationToken ct);

    /// <summary>The downloads it is waiting for, or can't import.</summary>
    Task<IReadOnlyList<QueueEntry>> GetQueueAsync(ServiceEndpoint service, CancellationToken ct);

    /// <summary>Takes a download off its list and out of the download client, and makes it look for another one.</summary>
    Task RejectDownloadAsync(ServiceEndpoint service, int queueId, CancellationToken ct);
}

/// <summary>
/// Links the ids that the watch history uses to those of movie and TV databases. It can also have titles that no
/// <see cref="ILibrarySource"/> knows.
/// </summary>
public interface IMediaServer : IPosterSource, ITitleRemover
{
    Task<IReadOnlyList<ServerLibrary>> GetLibrariesAsync(ServiceEndpoint service, CancellationToken ct);
    Task<IReadOnlyList<MediaServerEntry>> GetItemsAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct);
    Task<IReadOnlyList<EpisodeFile>> GetEpisodesAsync(ServiceEndpoint service, string ratingKey, CancellationToken ct);

    /// <summary>What someone is watching at this moment.</summary>
    Task<IReadOnlyList<PlayingEntry>> GetPlayingAsync(ServiceEndpoint service, CancellationToken ct);

    /// <summary>Makes it look again at the folder of a title, so it notices that the files are gone.</summary>
    Task RefreshAsync(ServiceEndpoint service, string ratingKey, CancellationToken ct);
}

/// <summary>Knows who watched what and when.</summary>
public interface IWatchHistorySource : IServiceIntegration
{
    /// <summary>Whether it knows how long and how far someone watched, and not only that something was watched. The most detailed source wins.</summary>
    bool IsDetailed { get; }

    Task<PlayHistory> GetPlaysAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct);
}

/// <summary>Knows who asked for what.</summary>
public interface IRequestSource : IServiceIntegration
{
    Task<IReadOnlyList<RequestEntry>> GetRequestsAsync(ServiceEndpoint service, IReadOnlySet<MediaKind> kinds, CancellationToken ct);

    /// <summary>Forgets a title with all its requests, so people can ask for it again.</summary>
    Task ForgetTitleAsync(ServiceEndpoint service, int mediaId, CancellationToken ct);

    /// <summary>Makes it check what is still there, so people can ask again for seasons that are gone.</summary>
    Task CheckAvailabilityAsync(ServiceEndpoint service, CancellationToken ct);
}

/// <summary>Downloads things. What it has is always asked live, because it changes by the minute.</summary>
public interface IDownloadSource : IServiceIntegration
{
    Task<IReadOnlyList<DownloadEntry>> GetDownloadsAsync(ServiceEndpoint service, CancellationToken ct);

    /// <summary>The folders it downloads to.</summary>
    Task<DownloadFolders> GetFoldersAsync(ServiceEndpoint service, CancellationToken ct);
}

/// <summary>Downloads torrents, which stay to be uploaded to others.</summary>
public interface ITorrentSource : IDownloadSource
{
    /// <summary>All files of a torrent. Null when it only gave some of them, because then nobody knows what else goes with it.</summary>
    Task<IReadOnlyList<TorrentFile>?> GetFilesAsync(ServiceEndpoint service, DownloadEntry torrent, CancellationToken ct);
    Task RemoveAsync(ServiceEndpoint service, string hash, bool withFiles, CancellationToken ct);

    /// <summary>Whether it moves the files that it removes to a recycle bin. Then no space comes back yet.</summary>
    Task<bool> UsesRecycleBinAsync(ServiceEndpoint service, CancellationToken ct);
}

/// <param name="DownloadId">What the download client calls the download. For a torrent its hash.</param>
/// <param name="FilePath">The file in the download, before it was imported.</param>
/// <param name="ItemId">The movie or the episode that it became.</param>
public record ImportEntry(long ExternalId, string? DownloadId, string? SourceTitle, string? FilePath, int? ItemId, DateTime ImportedAt);

/// <param name="Path">Where the download is.</param>
/// <param name="Problem">Why it can't be imported. Null when it only has to wait.</param>
public record QueueEntry(int Id, string? DownloadId, string Title, string? Path, string? Problem);

/// <param name="RatingKey">The movie or the series.</param>
public record PlayingEntry(string RatingKey, string UserName);

/// <param name="Path">Relative to the folder it is saved in.</param>
/// <param name="IsWanted">False for a part of the torrent that is not downloaded.</param>
public record TorrentFile(string Path, long SizeBytes, bool IsWanted);

/// <param name="Completed">Where finished downloads are, each in a file or folder of its own.</param>
/// <param name="Categories">The folders for categories, which are inside those or somewhere else.</param>
/// <param name="Working">Where downloads are that are not finished, and other folders that it needs for itself.</param>
public record DownloadFolders(IReadOnlyList<string> Completed, IReadOnlyList<string> Categories, IReadOnlyList<string> Working);

public record LibraryEntry(int ExternalId, string Title, string SortTitle)
{
    public int? Year { get; init; }
    public int? TmdbId { get; init; }
    public int? TvdbId { get; init; }
    public string? ImdbId { get; init; }
    public string? Path { get; init; }
    public string? FileKey { get; init; }
    public string? Quality { get; init; }
    public string? Status { get; init; }
    public string? Library { get; init; }

    /// <summary>See <see cref="ServerLibrary"/>.</summary>
    public string? LibraryId { get; init; }
    public long SizeBytes { get; init; }
    public DateTime? AddedAt { get; init; }
    public bool? Monitored { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Languages { get; init; } = [];
    public double? Rating { get; init; }
    public int? RuntimeMinutes { get; init; }
    public string? Certification { get; init; }
    public string? Studio { get; init; }
    public int? Resolution { get; init; }
    public string? VideoCodec { get; init; }
    public string? PosterVersion { get; init; }

    /// <summary>The other places it is in, next to its path.</summary>
    public IReadOnlyList<string> OtherPaths { get; init; } = [];
    public IReadOnlyList<LibrarySeason> Seasons { get; init; } = [];
}

/// <param name="EpisodeCount">All episodes, also the ones that are not on disk.</param>
public record LibrarySeason(int SeasonNumber, long SizeBytes, int EpisodeCount, int EpisodeFileCount);

/// <summary>One episode on disk. When a file has more than one episode, the first one gets the size of the file.</summary>
public record EpisodeFile(int SeasonNumber, int EpisodeNumber, long SizeBytes, string? Path, string? Quality, int? Resolution, string? VideoCodec, IReadOnlyList<string> Languages)
{
    public DateTime? AddedAt { get; init; }

    /// <summary>The other versions of the same episode.</summary>
    public IReadOnlyList<string> OtherPaths { get; init; } = [];
}

/// <summary>A library of a media server with movies or series.</summary>
/// <param name="Id">As "id of the server:id of the library", so it can't be mixed up with one of another server.</param>
public record ServerLibrary(string Id, string Name, MediaKind Kind);

public record MediaServerEntry(MediaKind Kind, string ServerId, string RatingKey, LibraryEntry Details);

/// <param name="ServerId">The media server that the ids of the plays belong to.</param>
public record PlayHistory(string? ServerId, IReadOnlyList<PlayEntry> Plays);

public record PlayEntry(long ExternalId, MediaKind Kind, string Title, DateTime WatchedAt)
{
    public string? RatingKey { get; init; }
    public int? Year { get; init; }
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public string? EpisodeTitle { get; init; }
    public DateTime? StartedAt { get; init; }

    /// <summary>The same for plays that continue each other.</summary>
    public long? GroupId { get; init; }

    /// <summary>Who it was, the way this service shows it.</summary>
    public required string UserName { get; init; }

    /// <summary>The account in the media server, which connects the person to other services.</summary>
    public long? AccountId { get; init; }
    public string? AccountName { get; init; }
    public int DurationSeconds { get; init; }
    public int PercentComplete { get; init; }
    public bool Completed { get; init; }

    /// <summary>Someone marked it as watched, without playing it.</summary>
    public bool IsMarked { get; init; }
}

public record RequestEntry(MediaKind Kind, int? TmdbId, int? TvdbId, DateTime RequestedAt, IReadOnlyList<int> Seasons, string UserName, long? AccountId, string? AccountName)
{
    public int? ExternalId { get; init; }

    /// <summary>The title in this service, which can have more requests.</summary>
    public int? ExternalMediaId { get; init; }
}

public enum DownloadState
{
    Downloading,
    Paused,
    Seeding,
    Finished,
    Failed,

    /// <summary>Someone, or the service itself, took it off the list before it was finished.</summary>
    Removed
}

public record DownloadEntry(string ExternalId, string Name, long SizeBytes, DownloadState State)
{
    /// <summary>For a torrent: the host name of the tracker.</summary>
    public string? Source { get; init; }
    public string? Category { get; init; }
    public string? Folder { get; init; }

    /// <summary>For a torrent: the size with the parts that are not downloaded.</summary>
    public long? TotalBytes { get; init; }

    /// <summary>The folder that the paths of its files are relative to.</summary>
    public string? SavePath { get; init; }

    /// <summary>What Radarr and Sonarr call this download.</summary>
    public string? DownloadId { get; init; }
    public DateTime? AddedAt { get; init; }
    public DateTime? FinishedAt { get; init; }
    public double? Ratio { get; init; }
    public long? UploadedBytes { get; init; }
    public long? SeedingSeconds { get; init; }
    public int Percent { get; init; }

    /// <summary>The state in the words of the service.</summary>
    public string? Detail { get; init; }
}

public enum ServiceProblem
{
    /// <summary>Nothing answered.</summary>
    Unreachable,

    /// <summary>The key, token or password was refused.</summary>
    Refused,

    /// <summary>Something else than this service answered.</summary>
    WrongAddress,

    /// <summary>The service points to another address.</summary>
    Moved,
    UntrustedCertificate,

    /// <summary>It answered with an error, or with something that can't be right.</summary>
    BadAnswer
}

/// <summary>A problem with a service, described for the user.</summary>
public class ServiceException(ServiceProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
    public ServiceProblem Problem => problem;

    /// <summary>The address that will probably work.</summary>
    public string? SuggestedUrl { get; init; }

    /// <summary>The status it answered with, when it answered.</summary>
    public System.Net.HttpStatusCode? Status { get; init; }

    /// <summary>What the service itself said about it, when that was short.</summary>
    public string? Answer { get; init; }
}
