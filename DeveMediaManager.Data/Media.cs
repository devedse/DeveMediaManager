namespace DeveMediaManager.Data;

public enum MediaKind
{
    Movie,
    Series
}

/// <summary>A movie or series that takes up space, combined from all services.</summary>
public class MediaItem
{
    public int Id { get; set; }
    public MediaKind Kind { get; set; }
    public int ServiceConnectionId { get; set; }
    public ServiceConnection? ServiceConnection { get; set; }

    /// <summary>The id in the service it comes from: Radarr or Sonarr, or the media server for titles only that one knows.</summary>
    public int ExternalId { get; set; }
    public required string Title { get; set; }
    public required string SortTitle { get; set; }
    public int? Year { get; set; }
    public int? TmdbId { get; set; }
    public int? TvdbId { get; set; }
    public string? ImdbId { get; set; }
    public string? Path { get; set; }

    /// <summary>The other places it is in. A media server can have a series in more than one folder, and a movie in more than one file.</summary>
    public List<string> OtherPaths { get; set; } = [];
    public string? Quality { get; set; }

    /// <summary>For series: whether new episodes are still coming, as Sonarr reports it.</summary>
    public string? Status { get; set; }
    public long SizeBytes { get; set; }
    public DateTime? AddedAt { get; set; }

    /// <summary>For a series: when its newest episode came in. Null when that isn't known.</summary>
    public DateTime? NewestEpisodeAt { get; set; }
    public int EpisodeCount { get; set; }

    /// <summary>How many episodes are on disk.</summary>
    public int EpisodeFileCount { get; set; }

    /// <summary>The name of the library in the media server, e.g. "Kids".</summary>
    public string? Library { get; set; }

    /// <summary>The libraries of the media servers that it is in, see <see cref="ServiceConnection.LeftOutLibraries"/>.</summary>
    public List<string> LibraryIds { get; set; } = [];

    /// <summary>Whether it is only in libraries that this app doesn't have to look at. No page shows it then, and no rule finds it.</summary>
    public bool IsLeftOut { get; set; }

    /// <summary>For a movie the last folder and the name of the file, which are the same in every service, whatever they call the rest of the path.</summary>
    public string? FileKey { get; set; }

    /// <summary>What it is in the media servers, as "number of the service:id over there".</summary>
    public List<string> ServerKeys { get; set; } = [];

    /// <summary>Why what is known about it may be wrong. Null when all is well.</summary>
    public Doubt? Doubt { get; set; }
    public bool? Monitored { get; set; }
    public List<string> Genres { get; set; } = [];
    public List<string> Tags { get; set; } = [];

    /// <summary>The spoken languages in the file.</summary>
    public List<string> Languages { get; set; } = [];

    /// <summary>From 0 to 10.</summary>
    public double? Rating { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string? Certification { get; set; }

    /// <summary>The studio of a movie, or the network of a series.</summary>
    public string? Studio { get; set; }

    /// <summary>The height in pixels: 1080, 2160, … For a series the one most episodes have.</summary>
    public int? Resolution { get; set; }
    public string? VideoCodec { get; set; }

    /// <summary>Changes when there is another poster. Null when the service has none.</summary>
    public string? PosterVersion { get; set; }

    /// <summary>What the episodes looked like when they were last read, so they are only read again after a change.</summary>
    public string? EpisodesVersion { get; set; }
    public List<MediaSeason> Seasons { get; set; } = [];
    public List<MediaRequest> Requests { get; set; } = [];
}

/// <summary>Why a title may look as if nobody watched or protects it, while someone does. No rule removes it by itself then.</summary>
public enum Doubt
{
    /// <summary>The media server doesn't show it, or takes it for something else. What people watch of it isn't seen then.</summary>
    NotInServer,

    /// <summary>Someone watched something with this name, and it isn't known whether that was this one.</summary>
    LoosePlays,

    /// <summary>Radarr or Sonarr knows it, but can't find its files. Only the media server has those.</summary>
    LostByManager
}

public class MediaSeason
{
    public int Id { get; set; }
    public int MediaItemId { get; set; }
    public int SeasonNumber { get; set; }
    public long SizeBytes { get; set; }
    public int EpisodeCount { get; set; }
    public int EpisodeFileCount { get; set; }

    /// <summary>The numbers of the episodes that are on disk. Empty when that isn't known.</summary>
    public List<int> EpisodesOnDisk { get; set; } = [];
}

/// <summary>The poster of a title, kept here so it also shows when the service it came from is down.</summary>
public class MediaPoster
{
    public int MediaItemId { get; set; }
    public required string Version { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Bytes { get; set; }
}

/// <summary>
/// One time someone played a movie or an episode. Plays of titles that are no longer in the library are kept as well
/// (without a <see cref="MediaItemId"/>), because they are still part of what people watched.
/// </summary>
public class MediaPlay
{
    public long Id { get; set; }
    public int ServiceConnectionId { get; set; }

    /// <summary>The id of the play in the service it came from.</summary>
    public long ExternalId { get; set; }
    public int? MediaItemId { get; set; }
    public MediaKind Kind { get; set; }

    /// <summary>The media server's id of the movie or series.</summary>
    public string? RatingKey { get; set; }
    public required string Title { get; set; }
    public int? Year { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
    public string? EpisodeTitle { get; set; }

    /// <summary>Who it was, in the words of the service it came from.</summary>
    public required string UserName { get; set; }

    /// <summary>The number of the media server account. The best way to recognize a person, but not every service knows it.</summary>
    public long? AccountId { get; set; }

    /// <summary>The name of the media server account. Unlike <see cref="UserName"/> it is the same in every service.</summary>
    public string? AccountName { get; set; }

    /// <summary>The name on the pages: one name per person, whatever the services call them.</summary>
    public required string Person { get; set; }

    /// <summary>Someone who stops and continues later has more than one play, which together have one group.</summary>
    public long? GroupId { get; set; }
    public DateTime? StartedAt { get; set; }

    /// <summary>When it ended.</summary>
    public DateTime WatchedAt { get; set; }
    public int DurationSeconds { get; set; }
    public int PercentComplete { get; set; }

    /// <summary>Whether it counts as watched to the end.</summary>
    public bool Completed { get; set; }

    /// <summary>It was only marked as watched in the media server, without playing it.</summary>
    public bool IsMarked { get; set; }

    /// <summary>Another service knows more about this same play, so this one is not counted.</summary>
    public bool IsDuplicate { get; set; }
}

public class MediaRequest
{
    public int Id { get; set; }
    public int ServiceConnectionId { get; set; }

    /// <summary>The number of the request in the service itself. Null when it was stored by a version that didn't need it.</summary>
    public int? ExternalId { get; set; }

    /// <summary>The number of the title in the service itself. Every request for the same title has the same one.</summary>
    public int? ExternalMediaId { get; set; }
    public int MediaItemId { get; set; }
    public required string UserName { get; set; }
    public long? AccountId { get; set; }
    public string? AccountName { get; set; }

    /// <summary>The name on the pages, see <see cref="MediaPlay.Person"/>.</summary>
    public required string Person { get; set; }
    public DateTime RequestedAt { get; set; }

    /// <summary>For a series: which seasons were requested.</summary>
    public List<int> Seasons { get; set; } = [];
}
