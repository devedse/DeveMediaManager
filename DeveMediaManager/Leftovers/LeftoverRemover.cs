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
public sealed class LeftoverRemover(AppDbContext db, ServiceStore services, LibraryFolders libraryFolders, MediaDisk disk, FileRemover files)
{
    public sealed record Payload(string Path, bool IsAutomatic);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        if (await db.Leftovers.FirstOrDefaultAsync(l => l.Path == job.Path, ct) is not { } leftover)
        {
            log.Summarize("It was gone already.");
            return;
        }

        var setting = await db.FeatureSettings.FirstOrDefaultAsync(f => f.Key == FeatureCatalog.Leftovers.Key, ct);
        if (job.IsAutomatic && (!leftover.CanGo || setting is not { Enabled: true, Mode: RemovalMode.Auto, Auto.PausedBecause: null }))
        {
            log.Summarize("It stays: the settings of the Leftovers page don't let it go anymore.");
            return;
        }

        if (leftover.Reason == LeftoverReason.Busy) throw new RemovalException($"{leftover.Name} is still busy, so it stays.");
        await CheckClientsAsync(leftover, ct);
        await CheckLinksAsync(leftover, ct);
        var freed = await files.RemoveAsync(leftover.Path, leftover.Files, leftover.Explanation.TrimEnd('.'), log);
        await RejectAsync(leftover, log, ct);
        if (job.IsAutomatic && setting is { Auto.Confirmed: > 0 }) setting.Auto.Confirmed--;
        db.Leftovers.Remove(leftover);
        await db.SaveChangesAsync(ct);
        log.Summarize($"{(freed > 0 ? $"{Text.Size(freed)} is free again." : "This gave no space back.")} {leftover.Explanation}");
    }

    /// <summary>The same thing can be downloaded again since the last check, in the same folder.</summary>
    private async Task CheckClientsAsync(Leftover leftover, CancellationToken ct)
    {
        foreach (var source in await services.GetAsync<IDownloadSource>(ct))
        {
            var busy = (await source.Integration.GetDownloadsAsync(services.ToEndpoint(source.Connection), ct)).FirstOrDefault(entry =>
                // The place of a torrent with one file is that of the file, so its folder is somewhere in the middle.
                (source.Integration is ITorrentSource || entry.State is DownloadState.Downloading or DownloadState.Paused) && (entry.Name == leftover.Name || entry.Folder?.Split(['/', '\\']).Contains(leftover.Name) == true));
            if (busy is not null) throw new RemovalException($"{source.Connection.Name} is using {leftover.Name} again, so it stays.");
        }
    }

    private async Task CheckLinksAsync(Leftover leftover, CancellationToken ct)
    {
        var scan = await disk.ScanAsync(ct, MediaDisk.OldestForLinks);
        var library = await libraryFolders.FindAsync(scan, ct);
        if (leftover.Files.Select(file => library.FindSymbolicLink(scan, file.Path)).FirstOrDefault(link => link is not null) is { } link) throw new RemovalException($"{link} is a link to it, so it stays.");
    }

    private async Task RejectAsync(Leftover leftover, IActivityLog log, CancellationToken ct)
    {
        if (leftover.QueueId is not { } queueId || (await services.GetAsync<ILibrarySource>(ct)).FirstOrDefault(s => s.Connection.Id == leftover.QueueConnectionId) is not { } source) return;
        try
        {
            // The numbers in the queue change when that service restarts, so look again which one it is.
            var service = services.ToEndpoint(source.Connection);
            var queued = (await source.Integration.GetQueueAsync(service, ct)).FirstOrDefault(entry => entry.Id == queueId && (entry.Title == leftover.Name || entry.Path?.EndsWith(leftover.Name, StringComparison.Ordinal) == true));
            if (queued is null) return;
            await source.Integration.RejectDownloadAsync(service, queueId, ct);
            await log.InfoAsync($"{source.Connection.Name} will not take this one again, and looks for another");
        }
        catch (ServiceException ex)
        {
            await log.WarnAsync($"{ex.Message} So {source.Connection.Name} may still be waiting for it.");
        }
    }
}
