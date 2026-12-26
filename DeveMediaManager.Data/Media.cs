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

    /// <summary>The id in Radarr or Sonarr.</summary>
    public int ExternalId { get; set; }
    public required string Title { get; set; }
    public required string SortTitle { get; set; }
    public int? Year { get; set; }
    public int? TmdbId { get; set; }
    public int? TvdbId { get; set; }
    public string? ImdbId { get; set; }
    public string? Path { get; set; }
    public string? Quality { get; set; }

    /// <summary>For series: whether new episodes are still coming, as Sonarr reports it.</summary>
    public string? Status { get; set; }
    public long SizeBytes { get; set; }
    public DateTime? AddedAt { get; set; }
    public int EpisodeCount { get; set; }
    public int EpisodeFileCount { get; set; }
    public List<MediaSeason> Seasons { get; set; } = [];
    public List<MediaRequest> Requests { get; set; } = [];
}

public class MediaSeason
{
    public int Id { get; set; }
    public int MediaItemId { get; set; }
    public int SeasonNumber { get; set; }
    public long SizeBytes { get; set; }
    public int EpisodeCount { get; set; }
    public int EpisodeFileCount { get; set; }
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
    public required string UserName { get; set; }

    /// <summary>The name of the media server account. Unlike <see cref="UserName"/> it is the same in every service.</summary>
    public string? AccountName { get; set; }
    public DateTime WatchedAt { get; set; }
    public int DurationSeconds { get; set; }
    public int PercentComplete { get; set; }

    /// <summary>Whether it counts as watched to the end.</summary>
    public bool Completed { get; set; }
}

public class MediaRequest
{
    public int Id { get; set; }
    public int MediaItemId { get; set; }
    public required string UserName { get; set; }
    public DateTime RequestedAt { get; set; }
}
