namespace DeveMediaManager.Data;

public enum ActivityKind
{
    Sync,
    Services,
    Settings,
    Account,

    /// <summary>Movies, series and seasons that were removed.</summary>
    Titles,
    Torrents,
    Leftovers,
    Duplicates
}

public enum ActivityStatus
{
    Running,
    Succeeded,
    /// <summary>Finished, but part of it did not work.</summary>
    Warning,
    Failed,
    /// <summary>The app stopped while it was running.</summary>
    Interrupted
}

public enum ActivityLevel
{
    Info,
    Warning,
    Error
}

/// <summary>One thing the app did: what, why, who or what started it, and how it ended.</summary>
public class Activity
{
    public long Id { get; set; }
    public ActivityKind Kind { get; set; }
    public ActivityStatus Status { get; set; }
    public required string Title { get; set; }
    public required string Reason { get; set; }
    public required string TriggeredBy { get; set; }
    public string? Summary { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public long BytesFreed { get; set; }
    public List<ActivityStep> Steps { get; set; } = [];
}

/// <summary>One line in the log of an <see cref="Activity"/>.</summary>
public class ActivityStep
{
    public long Id { get; set; }
    public long ActivityId { get; set; }
    public DateTime At { get; set; }
    public ActivityLevel Level { get; set; }
    public required string Message { get; set; }
    public string? Path { get; set; }
    public long? Bytes { get; set; }
}
