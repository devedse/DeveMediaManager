namespace DeveMediaManager.Data;

/// <summary>A tab on the Movies or Series page: filters with a name, which can also remove by themselves what they match.</summary>
public class TitleRule
{
    public int Id { get; set; }
    public MediaKind Kind { get; set; }
    public required string Name { get; set; }

    /// <summary>The filters, exactly as the page made them. See TitleFilter.</summary>
    public required string FiltersJson { get; set; }
    public RemovalMode Mode { get; set; }

    public DateTime CreatedAt { get; set; }
    public AutoState Auto { get; set; } = new();
}

/// <summary>
/// A title that must stay. It has everything that says which movie or series it is, and not only the number of the row:
/// a service can be connected again, and can find out a number of a title that it didn't know before.
/// </summary>
public class KeptTitle
{
    /// <summary>For <see cref="RuleId"/>: no rule may remove it, and nobody can by hand either.</summary>
    public const int EveryRule = 0;

    public int Id { get; set; }

    /// <summary>The only rule that has to leave it alone, or <see cref="EveryRule"/>.</summary>
    public int RuleId { get; set; }
    public MediaKind Kind { get; set; }

    /// <summary>What it was called in this app when it was excluded.</summary>
    public required string Key { get; set; }
    public required string Title { get; set; }
    public int? Year { get; set; }
    public int? TmdbId { get; set; }
    public int? TvdbId { get; set; }

    /// <summary>For what has no number in any database, such as a home video: which one it is in its service.</summary>
    public int? ServiceConnectionId { get; set; }
    public int? ExternalId { get; set; }
    public required string KeptBy { get; set; }
    public DateTime KeptAt { get; set; }
}

/// <summary>
/// One file that Radarr or Sonarr took over from a download. They forget this together with the title, and by then it is
/// what tells "no longer needed" apart from "never imported", so it is kept here.
/// </summary>
public class ImportRecord
{
    public long Id { get; set; }

    /// <summary>Not a foreign key: it stays when the service is disconnected.</summary>
    public int ServiceConnectionId { get; set; }

    /// <summary>The number in the history of the service. After a new installation it can be used again.</summary>
    public long ExternalId { get; set; }

    /// <summary>For a torrent its hash. In capitals.</summary>
    public string? DownloadId { get; set; }
    public string? SourceTitle { get; set; }

    /// <summary>The name of the file in the download.</summary>
    public string? FileName { get; set; }

    /// <summary>The whole path, because a download can have the same name in more than one folder. Null for what older versions stored.</summary>
    public string? FilePath { get; set; }

    /// <summary>The movie or the episode, by its number in the service. Null when it isn't known, as for what older versions stored.</summary>
    public int? ItemId { get; set; }
    public DateTime ImportedAt { get; set; }
}

/// <summary>When a torrent of this tracker may go, once its title is no longer in the library. Without a rule it is never touched.</summary>
public class TrackerRule
{
    public required string Tracker { get; set; }
    public RemovalMode Mode { get; set; }

    /// <summary>For how many days it has to be uploaded. 0 means that it can go at once.</summary>
    public double MinimumDays { get; set; }

    /// <summary>With this ratio it doesn't have to wait for the days. Null when only the days count.</summary>
    public double? MinimumRatio { get; set; }
    public AutoState Auto { get; set; } = new();
}

public enum TorrentUse
{
    Downloading,

    /// <summary>Its files can't be seen from here, so nothing can be said about them.</summary>
    Unknown,

    /// <summary>Radarr or Sonarr still has to import it, or could not.</summary>
    WaitingForImport,
    InUse,
    PartlyInUse,

    /// <summary>It was in the library once, and isn't anymore.</summary>
    NoLongerNeeded,

    /// <summary>It is not in the library, and as far as is known it never was. It may be the only copy.</summary>
    NeverImported
}

/// <summary>What is known about a torrent since the last check.</summary>
public class TorrentRecord
{
    public int ServiceConnectionId { get; set; }
    public required string Hash { get; set; }
    public required string Name { get; set; }
    public string? Tracker { get; set; }
    public string? Category { get; set; }
    public long SizeBytes { get; set; }
    public TorrentUse Use { get; set; }

    /// <summary>The part that only the torrent still uses.</summary>
    public long UnusedBytes { get; set; }

    /// <summary>How much space it gives back when it goes. Files with another link somewhere give nothing back.</summary>
    public long FreesBytes { get; set; }

    /// <summary>The rule of its tracker allows removing it now.</summary>
    public bool CanGo { get; set; }

    /// <summary>When the rule of its tracker allows it, if that only takes time.</summary>
    public DateTime? CanGoAt { get; set; }

    /// <summary>Why it can go, or why not, in words the user understands.</summary>
    public required string Explanation { get; set; }

    /// <summary>Another torrent uses the same files, so they have to stay when this one goes.</summary>
    public bool SharesFiles { get; set; }

    /// <summary>Something in it was never in the library, as far as is known. That goes for good when the torrent goes.</summary>
    public bool MayBeOnlyCopy { get; set; }
    public DateTime? AddedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public bool IsStopped { get; set; }
    public long SeedingSeconds { get; set; }
    public double? Ratio { get; set; }

    /// <summary>The title in the library that uses it.</summary>
    public int? MediaItemId { get; set; }
    public DateTime CheckedAt { get; set; }
    public List<FoundFile> Files { get; set; } = [];
}

public enum LeftoverReason
{
    /// <summary>It has programs in it. No movie or series needs those.</summary>
    Suspicious,
    Failed,

    /// <summary>What stayed behind after everything in it was imported.</summary>
    Imported,

    /// <summary>In the folder of the torrents, while no torrent has it.</summary>
    WithoutTorrent,

    /// <summary>It was downloaded, but not everything in it was imported. It may be the only copy.</summary>
    NeverImported,

    /// <summary>Neither the download client nor Radarr or Sonarr knows it.</summary>
    Unknown,

    /// <summary>Still being downloaded, or waiting for Radarr or Sonarr.</summary>
    Busy
}

/// <summary>Something in a folder for downloads that nothing needs anymore, or that is stuck there.</summary>
public class Leftover
{
    public int Id { get; set; }

    /// <summary>The download client it came from.</summary>
    public int ServiceConnectionId { get; set; }

    /// <summary>Where it is, as this app sees it.</summary>
    public required string Path { get; set; }
    public required string Name { get; set; }
    public LeftoverReason Reason { get; set; }
    public required string Explanation { get; set; }
    public bool IsFolder { get; set; }
    public long SizeBytes { get; set; }
    public long FreesBytes { get; set; }

    /// <summary>The newest date of the files in it.</summary>
    public DateTime ChangedAt { get; set; }

    /// <summary>The settings of the page allow removing it.</summary>
    public bool CanGo { get; set; }

    /// <summary>The Radarr or Sonarr that waits for it, with the number in its queue. Then it has to be removed there as well.</summary>
    public int? QueueConnectionId { get; set; }
    public int? QueueId { get; set; }

    /// <summary>What Radarr or Sonarr calls the download that it waits for. The numbers in its queue are given out again when it restarts.</summary>
    public string? QueueDownloadId { get; set; }
    public List<FoundFile> Files { get; set; } = [];
}

public enum DuplicateState
{
    Found,

    /// <summary>It can't be linked, see the explanation.</summary>
    Impossible,

    /// <summary>The start, the middle and the end are the same, but the rest is not.</summary>
    Different
}

/// <summary>Files with the same contents that each take up their own space.</summary>
public class DuplicateSet
{
    public int Id { get; set; }

    /// <summary>The size of one of them.</summary>
    public long SizeBytes { get; set; }
    public long FreesBytes { get; set; }
    public DuplicateState State { get; set; }
    public string? Explanation { get; set; }
    public List<FoundFile> Files { get; set; } = [];
}

/// <summary>A file as it was when it was found. Before anything happens to it, it has to be the same still.</summary>
public class FoundFile
{
    public required string Path { get; set; }
    public long SizeBytes { get; set; }

    /// <summary>The number of the file on its disk, which all hard links to it share.</summary>
    public string? FileId { get; set; }
    public int Links { get; set; }
    public DateTime ChangedAt { get; set; }

    /// <summary>For a file of a torrent: where it is in the library.</summary>
    public string? UsedAt { get; set; }
}

public enum JobKind
{
    RemoveTitle,
    RemoveTorrent,
    RemoveLeftover,
    LinkDuplicates,
    CheckTorrents,
    CheckLeftovers,
    FindDuplicates
}

/// <summary>Something that still has to be done. It is stored, so it also happens when the app restarts in between.</summary>
public class Job
{
    public long Id { get; set; }
    public JobKind Kind { get; set; }

    /// <summary>What it is about, in the form that belongs to its kind.</summary>
    public required string PayloadJson { get; set; }
    public required string Title { get; set; }
    public required string Reason { get; set; }
    public required string TriggeredBy { get; set; }

    /// <summary>
    /// What was started together: by one rule, or with one click. When a service stops answering, or the rule is changed,
    /// the rest of the group is forgotten.
    /// </summary>
    public required string GroupKey { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>Set when it starts. When it is set while nothing runs, the app stopped halfway, and it isn't tried again.</summary>
    public DateTime? StartedAt { get; set; }
}
