using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Activities;

/// <param name="Title">What happens, e.g. "Sync library".</param>
/// <param name="Reason">Why it happens, in words the user understands.</param>
/// <param name="TriggeredBy">A user name, or <see cref="Schedule"/>.</param>
public record ActivityStart(ActivityKind Kind, string Title, string Reason, string TriggeredBy)
{
    public const string Schedule = "Schedule";
}

public record ActivityLine(string Message, string? Path = null, long? Bytes = null);

/// <summary>The log of one running activity. Every line is stored right away, so the UI can follow along.</summary>
public interface IActivityLog
{
    long ActivityId { get; }
    Task InfoAsync(string message, string? path = null, long? bytes = null);
    Task WarnAsync(string message, string? path = null, long? bytes = null);
    Task ErrorAsync(string message, string? path = null, long? bytes = null);

    /// <summary>Adds many lines at once.</summary>
    Task InfoAsync(IEnumerable<ActivityLine> lines);

    /// <summary>Adds to how much space this activity gave back. Only for what is really free now.</summary>
    Task FreedAsync(long bytes);

    /// <summary>One sentence with the result, shown in the activity list.</summary>
    void Summarize(string summary);
}

/// <summary>
/// The single entry point for everything the app does. The activity is stored as running before <c>work</c> starts, and
/// completed with the outcome afterwards. If it cannot be stored, the work does not start: nothing happens unlogged.
/// </summary>
public interface IActivityRunner
{
    /// <summary>
    /// Failed if <paramref name="work"/> throws (the exception is rethrown), Warning if it logged a warning or an error,
    /// and Succeeded otherwise.
    /// </summary>
    Task<long> RunAsync(ActivityStart start, Func<IActivityLog, Task> work);

    /// <summary>Records something that already happened, such as a changed setting.</summary>
    Task<long> RecordAsync(ActivityStart start, string summary, ActivityStatus status = ActivityStatus.Succeeded);
}

public sealed class ActivityRunner(IDbContextFactory<AppDbContext> dbFactory, TimeProvider time) : IActivityRunner
{
    public async Task<long> RunAsync(ActivityStart start, Func<IActivityLog, Task> work)
    {
        var activity = new Activity
        {
            Kind = start.Kind,
            Status = ActivityStatus.Running,
            Title = start.Title,
            Reason = start.Reason,
            TriggeredBy = start.TriggeredBy,
            StartedAt = time.GetUtcNow().UtcDateTime
        };
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.Activities.Add(activity);
            await db.SaveChangesAsync();
        }

        var log = new ActivityLog(activity.Id, dbFactory, time);
        try
        {
            await work(log);
        }
        catch (Exception ex)
        {
            var reason = ex is OperationCanceledException ? "Cancelled before it was finished." : ex.Message;
            await log.ErrorAsync(reason);
            await FinishAsync(activity.Id, ActivityStatus.Failed, log.Summary ?? reason);
            throw;
        }

        await FinishAsync(activity.Id, log.HasProblems ? ActivityStatus.Warning : ActivityStatus.Succeeded, log.Summary);
        return activity.Id;
    }

    public async Task<long> RecordAsync(ActivityStart start, string summary, ActivityStatus status)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync();
        var activity = new Activity { Kind = start.Kind, Status = status, Title = start.Title, Reason = start.Reason, TriggeredBy = start.TriggeredBy, StartedAt = now, FinishedAt = now, Summary = summary };
        db.Activities.Add(activity);
        await db.SaveChangesAsync();
        return activity.Id;
    }

    private async Task FinishAsync(long id, ActivityStatus status, string? summary)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Activities.Where(a => a.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(a => a.Status, status)
            .SetProperty(a => a.Summary, summary)
            .SetProperty(a => a.FinishedAt, now));
    }

    private sealed class ActivityLog(long activityId, IDbContextFactory<AppDbContext> dbFactory, TimeProvider time) : IActivityLog
    {
        public long ActivityId => activityId;
        public string? Summary { get; private set; }
        public bool HasProblems { get; private set; }

        public void Summarize(string summary) => Summary = summary;
        public Task InfoAsync(string message, string? path, long? bytes) => AddAsync(ActivityLevel.Info, message, path, bytes);
        public Task WarnAsync(string message, string? path, long? bytes) => AddAsync(ActivityLevel.Warning, message, path, bytes);
        public Task ErrorAsync(string message, string? path = null, long? bytes = null) => AddAsync(ActivityLevel.Error, message, path, bytes);

        public async Task FreedAsync(long bytes)
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            await db.Activities.Where(a => a.Id == activityId).ExecuteUpdateAsync(set => set.SetProperty(a => a.BytesFreed, a => a.BytesFreed + bytes));
        }

        public Task InfoAsync(IEnumerable<ActivityLine> lines) => AddAsync(ActivityLevel.Info, lines);

        private Task AddAsync(ActivityLevel level, string message, string? path, long? bytes)
        {
            HasProblems |= level != ActivityLevel.Info;
            return AddAsync(level, [new ActivityLine(message, path, bytes)]);
        }

        private async Task AddAsync(ActivityLevel level, IEnumerable<ActivityLine> lines)
        {
            var now = time.GetUtcNow().UtcDateTime;
            await using var db = await dbFactory.CreateDbContextAsync();
            db.ActivitySteps.AddRange(lines.Select(line => new ActivityStep { ActivityId = activityId, At = now, Level = level, Message = line.Message, Path = line.Path, Bytes = line.Bytes }));
            await db.SaveChangesAsync();
        }
    }
}
