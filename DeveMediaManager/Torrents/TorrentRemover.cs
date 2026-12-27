using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Torrents;

/// <summary>
/// Lets the torrent client remove one torrent with its files, and waits until it is done. Files that the library uses have a
/// name of their own there, which stays.
/// </summary>
public sealed class TorrentRemover(AppDbContext db, ServiceStore services, TorrentCheck check, FolderSettings folders, MediaDisk disk, TimeProvider time)
{
    /// <param name="Tracker">The one whose automatic rule found it. Null when someone chose it by hand.</param>
    /// <param name="Seen">See <see cref="TorrentJudge.SeenOf"/>: what was known about it at that moment.</param>
    public sealed record Payload(int ConnectionId, string Hash, string Name, string? Tracker, string? Seen);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        var known = await db.Torrents.AsNoTracking().FirstOrDefaultAsync(t => t.ServiceConnectionId == job.ConnectionId && t.Hash == job.Hash, ct);
        var source = (await services.GetAsync<ITorrentSource>(ct)).FirstOrDefault(s => s.Connection.Id == job.ConnectionId);
        if (known is null || source is null)
        {
            log.Summarize("Nothing to remove: it no longer exists.");
            return;
        }

        var isAutomatic = job.Tracker is not null;
        if (isAutomatic && !await db.IsEnabledAsync(FeatureCatalog.Torrents, ct))
        {
            log.Summarize("Not removed: the Torrents page is turned off.");
            return;
        }

        if (await folders.IsMissingAsync(disk, ct)) throw new RemovalException("Not removed: the media folder is missing or empty, so DeveMediaManager can't check whether the files are still in use. Check Settings > Folders.");
        if (await check.LookAgainAsync(known, log, ct) is not { } look)
        {
            await ForgetAsync(known, ct);
            log.Summarize($"Nothing to remove: it no longer exists in {source.Connection.Name}.");
            return;
        }

        var record = look.Record;
        async Task<RemovalException> StaysAsync(string why)
        {
            await check.StoreAsync(record, ct); // So the page tells what is known now as well.
            return new RemovalException(why);
        }

        var rule = isAutomatic ? await db.TrackerRules.FirstOrDefaultAsync(r => r.Tracker == record.Tracker, ct) : null;
        if (isAutomatic && (!record.CanGo || record.Tracker != job.Tracker || rule is not { Mode: RemovalMode.Auto, Auto.PausedBecause: null }))
        {
            await check.StoreAsync(record, ct);
            log.Summarize(record.CanGo && record.Tracker == job.Tracker ? $"Not removed: Auto is turned off or paused for {record.Tracker}." : $"Not removed: it no longer matches the rule for its tracker. {record.Explanation}");
            return;
        }

        if (!look.IsComplete) throw await StaysAsync($"Not removed: {source.Connection.Name} returned an incomplete file list for {record.Name}, so DeveMediaManager can't tell what else would be deleted.");
        if (look.Link is not null) throw await StaysAsync($"Not removed: {look.Link} is a symbolic link to it, so your library would lose the file.");
        if (record.Files.Any(file => file.UsedAt == file.Path)) throw await StaysAsync("Not removed: your library uses these files directly from the torrent's folder (not hardlinked), so they would be deleted from your library too.");
        if (TorrentJudge.SeenOf(record) != job.Seen) throw await StaysAsync($"Not removed: {record.Name} has changed since {(isAutomatic ? "the last check" : "you selected it")}. {record.Explanation}");

        // Its files as they were seen a moment ago, for what comes back. The other torrent with the same files can be gone by now.
        var files = record.Files.Where(file => file.FileId is not null).ToList();
        if (files.Any(file => FileFacts.Read(file.Path) is not { } facts || facts.FileId != file.FileId || facts.Links != file.Links)) throw new RemovalException($"Not removed: the files of {record.Name} are being changed right now. Try again later.");
        var service = services.ToEndpoint(source.Connection);
        var withFiles = !record.SharesFiles;
        var hasBin = withFiles && await source.Integration.UsesRecycleBinAsync(service, ct);

        var client = source.Connection.Name;
        await log.InfoAsync(record.Files.OrderByDescending(file => file.SizeBytes).Take(200).Select(file => new ActivityLine(!withFiles ? $"{client} will keep this file, because another torrent uses it too" : file.UsedAt is null ? $"{client} will delete this file, because it is no longer in use" : $"{client} will delete this file. The hardlink in your library is kept: {file.UsedAt}", file.Path, file.SizeBytes)));
        disk.Forget();
        await source.Integration.RemoveAsync(service, job.Hash, withFiles, ct);
        // From here on it is gone there, whatever happens with its files.
        if (rule is { Auto.Confirmed: > 0 }) rule.Auto.Confirmed--;
        await db.SaveChangesAsync(CancellationToken.None);
        await ForgetAsync(record, CancellationToken.None);
        await log.InfoAsync(!withFiles ? $"{client} removed the torrent and kept its files" : files.Count == 0 ? $"{client} removed the torrent and its files" : $"{client} removed the torrent. Waiting until it has deleted {(files.Count == 1 ? "the file" : $"all {files.Count} files")}");

        long freed = 0;
        var kept = 0;
        if (withFiles && files.Count > 0)
        {
            var left = await DeletedFiles.WaitAsync(files.Select(file => file.Path), time, ct);
            kept = left.Count;
            foreach (var (path, bytes) in left.OrderByDescending(file => file.Value).Take(200)) await log.WarnAsync($"{client} didn't delete this file", path, bytes);
            // The same would happen with the next torrent.
            if (kept == files.Count) throw new DiskException($"{client} removed the torrent, but didn't delete its files. Check that {client} has permission to delete them. They will be listed on the Leftovers page after the next check.");
            if (kept == 0) await log.InfoAsync($"{client} deleted {(files.Count == 1 ? "the file" : $"all {files.Count} files")}");
            freed = hasBin ? 0 : files.Where(file => !left.ContainsKey(file.Path)).GroupBy(file => file.FileId).Where(names => names.Count() >= names.First().Links).Sum(names => names.First().SizeBytes);
        }
        else if (withFiles)
        {
            await log.InfoAsync(disk.IsThere ? "Its files were not found in the media folder, so the freed space is unknown" : "The media folder isn't mounted, so the freed space is unknown");
        }

        if (freed > 0) await log.FreedAsync(freed);
        var result = freed > 0 ? $"Removed from {client}, which freed {Text.Size(freed)}." : hasBin ? $"{client} moved the files to the recycling bin, so no space was freed yet." : $"Removed from {client}, but no space was freed.";
        log.Summarize($"{result}{(kept > 0 ? $" {client} didn't delete {Text.Count(kept, "file")}." : "")} {record.Explanation}");
    }

    private Task ForgetAsync(TorrentRecord record, CancellationToken ct) => db.Torrents.Where(t => t.ServiceConnectionId == record.ServiceConnectionId && t.Hash == record.Hash).ExecuteDeleteAsync(ct);
}
