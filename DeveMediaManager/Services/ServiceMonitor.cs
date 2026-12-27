using DeveMediaManager.Activities;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Library;

namespace DeveMediaManager.Services;

/// <summary>Checks every few minutes whether all services still work, so the Services page tells how it is now and not how it once was.</summary>
public sealed class ServiceMonitor(IServiceScopeFactory scopes, SyncWorker sync, TimeProvider time, ILogger<ServiceMonitor> logger) : Worker(logger)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(20);

    private readonly SemaphoreSlim _oneAtATime = new(1);
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    /// <summary>Checks all services, unless that just happened.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        await _oneAtATime.WaitAsync(ct);
        try
        {
            if (time.GetUtcNow() - _checkedAt < Fresh) return;
            await using var scope = scopes.CreateAsyncScope();
            var recovered = await scope.ServiceProvider.GetRequiredService<ServiceChecker>().CheckAllAsync(ct);
            _checkedAt = time.GetUtcNow();
            if (recovered.Count > 0) sync.Request($"{Text.Join(recovered)} {(recovered.Count == 1 ? "is" : "are")} available again", ActivityStart.Schedule);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    protected override async Task WorkAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await CheckAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Checking the services failed");
            }
        }
    }
}
