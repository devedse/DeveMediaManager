using System.Text.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Duplicates;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Jobs;

/// <summary>Works through the <see cref="JobQueue"/>, one job at a time and each in an activity of its own.</summary>
public sealed class JobWorker(IServiceScopeFactory scopes, JobQueue queue, WorkLock work, IActivityRunner activities, TimeProvider time, ILogger<JobWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ForgetUnfinishedAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await RunNextAsync(stoppingToken)) { }
                await AddScheduledAsync(stoppingToken);

                using var minute = new CancellationTokenSource(TimeSpan.FromMinutes(1), time);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, minute.Token);
                try
                {
                    await queue.Signals.WaitToReadAsync(wait.Token);
                    queue.Signals.TryRead(out _);
                }
                catch (OperationCanceledException)
                {
                    // Looks again, in case something is due by now.
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The job queue had a problem");
                await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// A job that was busy when the app stopped may be half done, so it isn't blindly tried again. What still has to go is
    /// found again by the next check.
    /// </summary>
    private async Task ForgetUnfinishedAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Jobs.Where(j => j.StartedAt != null).ExecuteDeleteAsync(ct);
    }

    private async Task AddScheduledAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<DuplicateFinder>().FindDueAsync(ct) is { } job) await queue.AddAsync([job], ct);
    }

    private async Task<bool> RunNextAsync(CancellationToken ct)
    {
        using var one = await work.TakeAsync(ct);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.Jobs.OrderBy(j => j.Id).FirstOrDefaultAsync(ct) is not { } job) return false;
        job.StartedAt = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        Exception? problem = null;
        try
        {
            await activities.RunAsync(new(KindOf(job.Kind), job.Title, job.Reason, job.TriggeredBy), log => RunAsync(job, scope.ServiceProvider, log, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            problem = ex;
            if (ex is not (ServiceException or DiskException or RemovalException)) logger.LogError(ex, "The job {Title} failed", job.Title);
            // A service that is down stays down for the next one as well. Something that is wrong with one title says nothing about the others.
            if (ex is not RemovalException) await GiveUpAsync(job, ex, ct);
        }

        await db.Jobs.Where(j => j.Id == job.Id).ExecuteDeleteAsync(CancellationToken.None);
        queue.SetDone(job, problem);
        return true;
    }

    private async Task GiveUpAsync(Job job, Exception ex, CancellationToken ct)
    {
        var others = await queue.CancelAsync(job.GroupKey, ct);
        if (others == 0) return;
        await activities.RecordAsync(new(KindOf(job.Kind), $"Stop with {Text.Count(others, "other", "others")}", $"\"{job.Title}\" failed: {ex.Message}", job.TriggeredBy),
            $"Nothing happened to {(others == 1 ? "it" : "them")}. Try again when the problem is solved.", ActivityStatus.Warning);
    }

    private static Task RunAsync(Job job, IServiceProvider services, IActivityLog log, CancellationToken ct)
    {
        T Payload<T>() => JsonSerializer.Deserialize<T>(job.PayloadJson, JobQueue.Json)!;
        return job.Kind switch
        {
            JobKind.RemoveTitle => services.GetRequiredService<TitleRemover>().RunAsync(Payload<TitleRemover.Payload>(), log, ct),
            JobKind.RemoveTorrent => services.GetRequiredService<TorrentRemover>().RunAsync(Payload<TorrentRemover.Payload>(), log, ct),
            JobKind.RemoveLeftover => services.GetRequiredService<LeftoverRemover>().RunAsync(Payload<LeftoverRemover.Payload>(), log, ct),
            JobKind.LinkDuplicates => services.GetRequiredService<DuplicateLinker>().RunAsync(Payload<DuplicateLinker.Payload>(), log, ct),
            JobKind.CheckTorrents => services.GetRequiredService<TorrentCheck>().RunAsync(log, isOwnActivity: true, ct),
            JobKind.CheckLeftovers => services.GetRequiredService<LeftoverCheck>().RunAsync(log, isOwnActivity: true, ct),
            JobKind.FindDuplicates => services.GetRequiredService<DuplicateFinder>().RunAsync(log, ct),
            _ => throw new InvalidOperationException($"There is no way to do {job.Kind}")
        };
    }

    private static ActivityKind KindOf(JobKind kind) => kind switch
    {
        JobKind.RemoveTitle => ActivityKind.Titles,
        JobKind.RemoveTorrent or JobKind.CheckTorrents => ActivityKind.Torrents,
        JobKind.RemoveLeftover or JobKind.CheckLeftovers => ActivityKind.Leftovers,
        _ => ActivityKind.Duplicates
    };
}
