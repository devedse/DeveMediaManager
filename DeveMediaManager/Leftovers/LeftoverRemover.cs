using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Leftovers;

/// <summary>Removes one leftover from the disk. When Radarr or Sonarr waits for it, they look for another download.</summary>
public sealed class LeftoverRemover(AppDbContext db, ServiceStore services, LeftoverCheck check, FileRemover files)
{
    /// <param name="Seen">See <see cref="LeftoverCheck.SeenOf"/>: something else can be in the same place by now.</param>
    public sealed record Payload(string Path, bool IsAutomatic, string? Seen);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        if (await db.Leftovers.AsNoTracking().FirstOrDefaultAsync(l => l.Path == job.Path, ct) is not { } known)
        {
            log.Summarize("Nothing to remove: it no longer exists.");
            return;
        }

        await CheckClientsAsync(known, ct);
        if (await check.LookAgainAsync(known, log, ct) is not { } leftover)
        {
            await ForgetAsync(known, ct);
            log.Summarize("Nothing to remove: it no longer exists.");
            return;
        }

        var setting = await db.FeatureSettings.FirstOrDefaultAsync(f => f.Key == FeatureCatalog.Leftovers.Key, ct);
        if (job.IsAutomatic && (!leftover.CanGo || setting is not { Enabled: true, Mode: RemovalMode.Auto, Auto.PausedBecause: null }))
        {
            await check.StoreAsync(leftover, ct);
            log.Summarize(leftover.CanGo ? "Not removed: Auto is turned off or paused for leftovers." : $"Not removed: it no longer matches the settings of the Leftovers page. {leftover.Explanation}");
            return;
        }

        if (leftover.Reason == LeftoverReason.Busy || LeftoverCheck.SeenOf(leftover) != job.Seen)
        {
            await check.StoreAsync(leftover, ct); // So the page tells what is known now as well.
            throw new RemovalException(leftover.Reason == LeftoverReason.Busy ? $"Not removed. {leftover.Explanation}"
                : $"Not removed: {leftover.Name} has changed since {(job.IsAutomatic ? "the last check" : "you selected it")}. {leftover.Explanation}");
        }

        var freed = await files.RemoveAsync(leftover.Path, leftover.Files, log);
        await RejectAsync(leftover, log, ct);
        if (job.IsAutomatic && setting is { Auto.Confirmed: > 0 }) setting.Auto.Confirmed--;
        await db.SaveChangesAsync(ct);
        await ForgetAsync(leftover, ct);
        log.Summarize($"{(freed > 0 ? $"Freed {Text.Size(freed)}." : "Removed, but no space was freed.")} {leftover.Explanation}");
    }

    /// <summary>The same thing can be downloaded again since the last check, in the same folder.</summary>
    private async Task CheckClientsAsync(Leftover leftover, CancellationToken ct)
    {
        // What is in the folder of a torrent can have the same name as that folder. The check after this one tells what is whose.
        var above = Path.GetDirectoryName(leftover.Path)!.Split(Path.DirectorySeparatorChar);
        foreach (var source in await services.GetAsync<IDownloadSource>(ct))
        {
            var busy = (await source.Integration.GetDownloadsAsync(services.ToEndpoint(source.Connection), ct)).FirstOrDefault(entry =>
                // The place of a torrent with one file is that of the file, so its folder is somewhere in the middle.
                (source.Integration is ITorrentSource || entry.State is DownloadState.Downloading or DownloadState.Paused) && (entry.Name == leftover.Name || entry.Folder?.Split(['/', '\\']).Contains(leftover.Name) == true)
                && !(source.Integration is ITorrentSource && above.Contains(entry.Folder?.Split(['/', '\\']).LastOrDefault())));
            if (busy is not null) throw new RemovalException($"Not removed: {leftover.Name} is in use by {(busy.Name == leftover.Name ? "a" : "the")} {(source.Integration is ITorrentSource ? "torrent" : "download")}{(busy.Name == leftover.Name ? "" : $" {busy.Name}")} in {source.Connection.Name}.");
        }
    }

    private Task ForgetAsync(Leftover leftover, CancellationToken ct) => db.Leftovers.Where(l => l.Path == leftover.Path).ExecuteDeleteAsync(ct);

    private async Task RejectAsync(Leftover leftover, IActivityLog log, CancellationToken ct)
    {
        if (leftover.QueueId is not { } queueId || (await services.GetAsync<ILibrarySource>(ct)).FirstOrDefault(s => s.Connection.Id == leftover.QueueConnectionId) is not { } source) return;
        try
        {
            // The numbers in the queue change when that service restarts, so look again which one it is.
            var service = services.ToEndpoint(source.Connection);
            var queued = (await source.Integration.GetQueueAsync(service, ct)).FirstOrDefault(entry => entry.Id == queueId && entry.DownloadId == leftover.QueueDownloadId && (entry.DownloadId is not null || entry.Title == leftover.Name || entry.Path?.EndsWith(leftover.Name, StringComparison.Ordinal) == true));
            if (queued is null) return;
            await source.Integration.RejectDownloadAsync(service, queueId, ct);
            await log.InfoAsync($"Added the release to the blocklist of {source.Connection.Name}, which will search for another one");
        }
        catch (ServiceException ex)
        {
            await log.WarnAsync($"{ex.Message} The download may still be in the queue of {source.Connection.Name}.");
        }
    }
}
