namespace DeveMediaManager.Infrastructure;

/// <summary>
/// Works in the background until the app stops. Whatever is cut off at that moment is no error: a database, for example,
/// calls a query that was stopped a failure, and that would end up in the log as a crash.
/// </summary>
public abstract class Worker(ILogger logger) : BackgroundService
{
    protected abstract Task WorkAsync(CancellationToken stoppingToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WorkAsync(stoppingToken);
        }
        catch (Exception ex) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Stopped halfway, because the app stops");
        }
    }
}
