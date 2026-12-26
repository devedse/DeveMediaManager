using System.Globalization;
using System.Threading.Channels;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>Runs the syncs, one at a time: on request, and otherwise when the last one is long enough ago.</summary>
public sealed class SyncWorker(IServiceScopeFactory scopes, IActivityRunner activities, TimeProvider time, ILogger<SyncWorker> logger) : BackgroundService
{
    private sealed record SyncRequest(string Reason, string TriggeredBy);

    // One waiting request is enough: it starts after the current sync, so it picks up every change made until then.
    private readonly Channel<SyncRequest> _requests = Channel.CreateBounded<SyncRequest>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private DateTime _lastAttempt = DateTime.MinValue;
    private volatile bool _running;

    public bool IsBusy => _running || _requests.Reader.Count > 0;

    public void Request(string reason, string triggeredBy) => _requests.Writer.TryWrite(new SyncRequest(reason, triggeredBy));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await FindDueAsync(stoppingToken) is { } due) Request(due.Reason, due.TriggeredBy);

                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(TimeSpan.FromMinutes(1));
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

    private async Task SyncAsync(SyncRequest request, CancellationToken ct)
    {
        _lastAttempt = time.GetUtcNow().UtcDateTime;
        await activities.RunAsync(new(ActivityKind.Sync, "Sync library", request.Reason, request.TriggeredBy), async log =>
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<LibrarySync>().RunAsync(log, ct);
        });
    }

    private async Task<SyncRequest?> FindDueAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.ServiceConnections.AnyAsync(ct)) return null;

        var settings = await AppSettings.LoadAsync(db, ct);
        var now = time.GetUtcNow().UtcDateTime;
        await db.Activities.Where(a => a.StartedAt < now.AddDays(-settings.KeepActivityDays)).ExecuteDeleteAsync(ct);

        var last = await GetSyncedAtAsync(db, ct);
        if (last is null || _lastAttempt > last) last = _lastAttempt;
        return now - last >= TimeSpan.FromHours(settings.SyncIntervalHours)
            ? new SyncRequest($"Runs every {(settings.SyncIntervalHours == 1 ? "hour" : $"{settings.SyncIntervalHours} hours")}", ActivityStart.Schedule)
            : null;
    }

    public static async Task<DateTime?> GetSyncedAtAsync(AppDbContext db, CancellationToken ct)
    {
        var value = (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == LibrarySync.SyncedAtSetting, ct))?.Value;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null;
    }
}
