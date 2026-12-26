using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Torrents;

/// <summary>Removes one torrent with its files. Files that the library uses have a name of their own there, which stays.</summary>
public sealed class TorrentRemover(AppDbContext db, ServiceStore services, LibraryFolders libraryFolders, MediaDisk disk)
{
    public sealed record Payload(int ConnectionId, string Hash, string Name, bool IsAutomatic);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        var record = await db.Torrents.FirstOrDefaultAsync(t => t.ServiceConnectionId == job.ConnectionId && t.Hash == job.Hash, ct);
        var source = (await services.GetAsync<ITorrentSource>(ct)).FirstOrDefault(s => s.Connection.Id == job.ConnectionId);
        if (record is null || source is null)
        {
            log.Summarize("It was gone already.");
            return;
        }

        var rule = record.Tracker is null ? null : await db.TrackerRules.FirstOrDefaultAsync(r => r.Tracker == record.Tracker, ct);
        if (job.IsAutomatic && (!record.CanGo || rule is not { Mode: RemovalMode.Auto, Auto.PausedBecause: null }))
        {
            log.Summarize("It stays: the rule of its tracker doesn't let it go anymore.");
            return;
        }

        var service = services.ToEndpoint(source.Connection);
        if (await source.Integration.FindAsync(service, job.Hash, ct) is not { } now)
        {
            await ForgetAsync(record, ct);
            log.Summarize($"{source.Connection.Name} didn't have it anymore.");
            return;
        }

        if (now.Name != record.Name || now.SizeBytes != record.SizeBytes) throw new RemovalException($"{record.Name} changed since the last check, so it stays. Check again first.");
        var files = record.Files.Where(file => file.FileId is not null).Select(file => (File: file, Now: FileFacts.Read(file.Path))).ToList();
        // A new link means that something started to use it, and that is exactly what this must not miss.
        if (files.Any(file => file.Now is { } facts && (facts.FileId != file.File.FileId || facts.Links != file.File.Links))) throw new RemovalException($"Something started or stopped using the files of {record.Name} since the last check, so it stays. Check again first.");
        if (files.Any(file => file.File.UsedAt == file.File.Path || (file.File.UsedAt is { } used && Path.IsPathRooted(used) && new FileInfo(used).LinkTarget is not null))) throw new RemovalException("The library uses these files straight from the folder of the torrent, so it stays.");
        if (await FindSymbolicLinkAsync(files.Select(file => file.File.Path), ct) is { } link) throw new RemovalException($"{link} is a link to it, so it stays.");
        // The one that had the same files can be gone by now, and another one can have come in since the last check.
        var isShared = await HasSharedFilesAsync(record, ct) || await SharesFilesNowAsync(source.Integration, service, now, ct);
        var withFiles = !isShared;
        var hasBin = withFiles && await source.Integration.UsesRecycleBinAsync(service, ct);

        await log.InfoAsync(record.Files.OrderByDescending(file => file.SizeBytes).Take(200).Select(file => new ActivityLine(!withFiles ? "Stays, because another torrent has it as well" : file.UsedAt is null ? "Goes, nothing uses it anymore" : $"Goes here, and stays at {file.UsedAt}", file.Path, file.SizeBytes)));
        disk.Forget();
        await source.Integration.RemoveAsync(service, job.Hash, withFiles, ct);
        await log.InfoAsync($"{source.Connection.Name} removed the torrent{(withFiles ? " and its files" : ", and left the files")}");

        long freed = 0;
        if (withFiles && files.Count > 0)
        {
            var left = await WaitUntilGoneAsync(files.Where(file => file.Now is not null).Select(file => file.File.Path).ToList(), ct);
            foreach (var file in left) await log.WarnAsync($"{source.Connection.Name} removed the torrent, but this file is still there", file, new FileInfo(file).Length);
            freed = hasBin ? 0 : files.Where(file => file.Now is not null && !left.Contains(file.File.Path)).GroupBy(file => file.Now!.Value.FileId).Where(names => names.Count() >= names.First().Now!.Value.Links).Sum(names => names.First().Now!.Value.SizeBytes);
        }
        else if (withFiles)
        {
            await log.InfoAsync("The media folder isn't connected to this app, so it can't see how much space came back");
        }

        if (freed > 0) await log.FreedAsync(freed);
        if (job.IsAutomatic && rule is { Auto.Confirmed: > 0 }) rule.Auto.Confirmed--;
        await ForgetAsync(record, ct);
        var why = withFiles ? record.Explanation.Replace(TorrentJudge.SharedNote, "") : record.Explanation;
        log.Summarize(freed > 0 ? $"{Text.Size(freed)} is free again. {why}" : hasBin ? $"{source.Connection.Name} moved the files to the recycle bin of its disk, so they still take up space. {why}" : $"This gave no space back. {why}");
    }

    private async Task<string?> FindSymbolicLinkAsync(IEnumerable<string> paths, CancellationToken ct)
    {
        if (!disk.IsThere) return null;
        var scan = await disk.ScanAsync(ct, MediaDisk.OldestForLinks);
        var library = await libraryFolders.FindAsync(scan, ct);
        return paths.Select(path => library.FindSymbolicLink(scan, path)).FirstOrDefault(link => link is not null);
    }

    private async Task<bool> HasSharedFilesAsync(TorrentRecord record, CancellationToken ct)
    {
        if (!record.SharesFiles) return false;
        var paths = record.Files.Select(file => file.Path).ToHashSet();
        return (await db.Torrents.AsNoTracking().Where(t => t.SharesFiles && (t.ServiceConnectionId != record.ServiceConnectionId || t.Hash != record.Hash)).ToListAsync(ct)).Any(other => other.Files.Any(file => paths.Contains(file.Path)));
    }

    /// <summary>Asks the client itself. When something isn't clear, the files stay.</summary>
    private static async Task<bool> SharesFilesNowAsync(ITorrentSource client, ServiceEndpoint service, DownloadEntry torrent, CancellationToken ct)
    {
        // Most torrents have a folder of their own, and then only one in the same folder can have the same files.
        var near = (await client.GetDownloadsAsync(service, ct)).Where(other => other.ExternalId != torrent.ExternalId && (other.Folder is null || torrent.Folder is null || IsSameOrIn(other.Folder, torrent.Folder) || IsSameOrIn(torrent.Folder, other.Folder))).ToList();
        if (near.Count == 0) return false;
        var own = await PathsOfAsync(torrent);
        foreach (var other in near)
            if (await PathsOfAsync(other) is var paths && (paths.Count == 0 || paths.Overlaps(own))) return true;
        return false;

        async Task<HashSet<string>> PathsOfAsync(DownloadEntry entry) => (await client.GetFilesAsync(service, entry.ExternalId, ct)).Select(file => $"{entry.SavePath?.TrimEnd('/', '\\')}/{file.Path}").ToHashSet();
    }

    private static bool IsSameOrIn(string path, string folder) => path == folder || path.StartsWith(folder.TrimEnd('/', '\\') + "/", StringComparison.Ordinal);

    private async Task ForgetAsync(TorrentRecord record, CancellationToken ct)
    {
        db.Torrents.Remove(record);
        await db.SaveChangesAsync(ct);
    }

    private static async Task<HashSet<string>> WaitUntilGoneAsync(List<string> files, CancellationToken ct)
    {
        var left = files.Where(File.Exists).ToHashSet();
        for (var i = 0; i < 40 && left.Count > 0; i++)
        {
            await Task.Delay(250, ct);
            left.RemoveWhere(file => !File.Exists(file));
        }

        return left;
    }
}
