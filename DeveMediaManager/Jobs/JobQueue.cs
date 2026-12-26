using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using DeveMediaManager.Data;
using DeveMediaManager.Removal;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Jobs;

/// <summary>
/// Keeps the sync and the jobs from working at the same time. A sync that read its lists before something was removed
/// would otherwise put it back.
/// </summary>
public sealed class WorkLock
{
    private readonly SemaphoreSlim _one = new(1);

    public async Task<IDisposable> TakeAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        return new Release(_one);
    }

    private sealed class Release(SemaphoreSlim one) : IDisposable
    {
        public void Dispose() => one.Release();
    }
}

/// <param name="Id">Another one for every problem.</param>
public record JobProblem(string Id, string Title, string Message);

/// <summary>What still has to be done, one thing after the other. It is stored, so nothing is forgotten when the app restarts.</summary>
public sealed class JobQueue(IDbContextFactory<AppDbContext> dbFactory, TimeProvider time)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>How long something automatic waits before it tries the same thing again. Otherwise it fails after every sync.</summary>
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromDays(1);
    private readonly ConcurrentDictionary<(JobKind, string), (string Group, DateTime At)> _refused = [];

    private readonly string _run = Guid.NewGuid().ToString("N");
    private long _done;

    internal ChannelReader<bool> Signals => _signals.Reader;

    /// <summary>Changes after every job that is done, so a page notices one that took less time than it takes to look.</summary>
    public string Version => $"{_run}-{Interlocked.Read(ref _done)}";

    /// <summary>The last one that didn't work.</summary>
    public JobProblem? LastProblem { get; private set; }

    public static Job Create(JobKind kind, object payload, string title, string reason, string triggeredBy, string groupKey) =>
        new() { Kind = kind, PayloadJson = JsonSerializer.Serialize(payload, payload.GetType(), Json), Title = title, Reason = reason, TriggeredBy = triggeredBy, GroupKey = groupKey };

    /// <summary>Adds jobs, and leaves out what is waiting already.</summary>
    public async Task<int> AddAsync(IReadOnlyCollection<Job> jobs, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var waiting = (await db.Jobs.Select(j => new { j.Kind, j.PayloadJson }).ToListAsync(ct)).Select(j => (j.Kind, j.PayloadJson)).ToHashSet();
        var fresh = jobs.Where(job => waiting.Add((job.Kind, job.PayloadJson))).ToList();
        foreach (var job in fresh) job.CreatedAt = time.GetUtcNow().UtcDateTime;
        db.Jobs.AddRange(fresh);
        await db.SaveChangesAsync(ct);
        _signals.Writer.TryWrite(true);
        return fresh.Count;
    }

    /// <summary>Adds what a rule found, without what couldn't go a short while ago. Returns how many of those there are.</summary>
    public async Task<int> AddAutomaticAsync(IReadOnlyCollection<Job> jobs, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var old in _refused.Where(entry => now - entry.Value.At >= TryAgainAfter)) _refused.TryRemove(old);
        var fresh = jobs.Where(job => !_refused.ContainsKey((job.Kind, job.PayloadJson))).ToList();
        await AddAsync(fresh, ct);
        return jobs.Count - fresh.Count;
    }

    internal void SetDone(Job job, Exception? problem)
    {
        Interlocked.Increment(ref _done);
        if (problem is not null) LastProblem = new JobProblem(Version, job.Title, problem.Message);
        if (problem is RemovalException) _refused[(job.Kind, job.PayloadJson)] = (job.GroupKey, time.GetUtcNow().UtcDateTime);
    }

    /// <summary>Forgets what was not started yet, and what couldn't go before.</summary>
    public async Task<int> CancelAsync(string groupKey, CancellationToken ct)
    {
        foreach (var entry in _refused.Where(entry => entry.Value.Group == groupKey)) _refused.TryRemove(entry);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Jobs.Where(j => j.GroupKey == groupKey && j.StartedAt == null).ExecuteDeleteAsync(ct);
    }
}
