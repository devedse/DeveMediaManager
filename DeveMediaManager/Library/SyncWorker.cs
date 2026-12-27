using System.Globalization;
using System.Threading.Channels;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>Runs the syncs, one at a time: on request, and otherwise when the last one is long enough ago.</summary>
public sealed class SyncWorker(IServiceScopeFactory scopes, IActivityRunner activities, WorkLock work, TimeProvider time, ILogger<SyncWorker> logger) : Worker(logger)
{
    /// <summary>After a sync that could not read everything, the next one doesn't wait for the normal interval.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    private static readonly TimeSpan CleanUpEvery = TimeSpan.FromDays(1);

    internal sealed record SyncRequest(string Reason, string TriggeredBy);

    // One waiting request is enough: it starts after the current sync, so it picks up every change made until then.
    private readonly Channel<SyncRequest> _requests = Channel.CreateBounded<SyncRequest>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private DateTime _cleanedUpAt = DateTime.MinValue;
    private volatile bool _running;
    private CancellationTokenSource? _interruption;

    /// <summary>Longer than a check takes. What is still busy after that, such as comparing big files, has nothing to do with the services.</summary>
    private static readonly TimeSpan PauseTimeout = TimeSpan.FromSeconds(10);

    public bool IsBusy => _running || _requests.Reader.Count > 0;

    public void Request(string reason, string triggeredBy) => _requests.Writer.TryWrite(new SyncRequest(reason, triggeredBy));

    /// <summary>
    /// Stops the sync that is running, and keeps the next one from starting until the result is disposed. For who removes a
    /// service: what a sync just read from it can't be stored anymore, and that would make all of it fail.
    /// </summary>
    public async Task<IDisposable?> PauseAsync()
    {
        lock (_requests) _interruption?.Cancel();
        using var enough = new CancellationTokenSource(PauseTimeout);
        try
        {
            return await work.TakeAsync(enough.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    protected override async Task WorkAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await FindDueAsync(stoppingToken) is { } due) Request(due.Reason, due.TriggeredBy);

                using var minute = new CancellationTokenSource(TimeSpan.FromMinutes(1), time);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, minute.Token);
                if (!await WaitAsync(wait.Token)) continue;

                _running = true;
                if (_requests.Reader.TryRead(out var request)) await SyncAsync(request, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The sync failed");
            }
            finally
            {
                _running = false;
            }
        }
    }

    private async Task<bool> WaitAsync(CancellationToken ct)
    {
        try
        {
            return await _requests.Reader.WaitToReadAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task SyncAsync(SyncRequest request, CancellationToken stoppingToken)
    {
        using var one = await work.TakeAsync(stoppingToken);
        using var interruption = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var ct = interruption.Token;
        lock (_requests) _interruption = interruption;
        try
        {
            await activities.RunAsync(new(ActivityKind.Sync, "Sync library", request.Reason, request.TriggeredBy), async log =>
            {
                try
                {
                    await using (var scope = scopes.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<LibrarySync>().RunAsync(log, ct);
                    await CheckAsync(scopes, log, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
                {
                    log.Summarize("Stopped, because a service was disconnected. It starts again right away.");
                }
            });
        }
        finally
        {
            lock (_requests) _interruption = null;
        }
    }

    /// <summary>Everything that follows from what the library is now.</summary>
    internal static async Task CheckAsync(IServiceScopeFactory scopes, IActivityLog log, CancellationToken ct)
    {
        // Radarr and the others may have moved or removed files since the last time.
        MediaDisk disk;
        await using (var scope = scopes.CreateAsyncScope()) disk = scope.ServiceProvider.GetRequiredService<MediaDisk>();
        disk.Forget();

        // Each with a database context of its own, so a problem with one doesn't get in the way of the others.
        // First where the library is, also when there is no download client: a rule has to notice it when the disk is gone.
        await RunAsync<LibraryFolders>(async library =>
        {
            if (disk.IsThere) await library.FindAsync(await disk.ScanAsync(ct), ct);
        });
        await RunAsync<TorrentCheck>(check => check.RunAsync(log, isOwnActivity: false, ct));
        await RunAsync<LeftoverCheck>(check => check.RunAsync(log, isOwnActivity: false, ct));
        await RunAsync<TitleRules>(rules => rules.RunAsync(ct));

        async Task RunAsync<T>(Func<T, Task> run) where T : notnull
        {
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                await run(scope.ServiceProvider.GetRequiredService<T>());
            }
            catch (Exception ex) when (ex is ServiceException or DiskException)
            {
                await log.ErrorAsync(ex.Message);
            }
        }
    }

    internal async Task<SyncRequest?> FindDueAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = await AppSettings.LoadAsync(db, ct);
        var now = time.GetUtcNow().UtcDateTime;
        if (now - _cleanedUpAt >= CleanUpEvery)
        {
            await CleanUpAsync(db, settings.KeepActivityDays, now, ct);
            _cleanedUpAt = now;
        }

        if (!await db.ServiceConnections.AnyAsync(ct)) return null;
        var interval = TimeSpan.FromHours(settings.SyncIntervalHours);
        var attempted = await GetDateAsync(db, LibrarySync.AttemptedAtSetting, ct);
        if (attempted is null) return new SyncRequest(await GetDateAsync(db, LibrarySync.SyncedAtSetting, ct) is null ? "Nothing was copied from the services yet" : "This version looks at more than the one before", ActivityStart.Schedule);
        if (now - attempted >= interval) return new SyncRequest($"Runs every {(settings.SyncIntervalHours == 1 ? "hour" : $"{settings.SyncIntervalHours} hours")}", ActivityStart.Schedule);
        return now - attempted >= RetryAfter && await GetDateAsync(db, LibrarySync.SyncedAtSetting, ct) is var synced && (synced is null || synced < attempted) && await db.ServiceConnections.AnyAsync(c => c.SyncProblem != null, ct)
            ? new SyncRequest("Not everything could be read the last time", ActivityStart.Schedule)
            : null;
    }

    private async Task CleanUpAsync(AppDbContext db, int days, DateTime now, CancellationToken ct)
    {
        var removed = await db.Activities.Where(a => a.StartedAt < now.AddDays(-days)).ExecuteDeleteAsync(ct);
        if (removed > 0) await activities.RecordAsync(new(ActivityKind.Settings, "Clean up the log", $"Activity is kept for {days} days, see Settings", ActivityStart.Schedule), $"{removed} old {(removed == 1 ? "entry" : "entries")} removed from the log");
    }

    public static async Task<DateTime?> GetDateAsync(AppDbContext db, string setting, CancellationToken ct)
    {
        var value = (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == setting, ct))?.Value;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null;
    }
}
