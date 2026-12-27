using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Torrents;

/// <summary>Removes one torrent with its files. Files that the library uses have a name of their own there, which stays.</summary>
public sealed class TorrentRemover(AppDbContext db, ServiceStore services, TorrentCheck check, FolderSettings folders, MediaDisk disk)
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
            log.Summarize("It was gone already.");
            return;
        }

        var isAutomatic = job.Tracker is not null;
        if (isAutomatic && !await db.IsEnabledAsync(FeatureCatalog.Torrents, ct))
        {
            log.Summarize("It stays: the Torrents page is turned off.");
            return;
        }

        if (await folders.IsMissingAsync(disk, ct)) throw new RemovalException("The folder with your media isn't there right now, or it is empty, so this app can't see what still uses it. See Settings, Folders.");
        if (await check.LookAgainAsync(known, log, ct) is not { } look)
        {
            await ForgetAsync(known, ct);
            log.Summarize($"{source.Connection.Name} didn't have it anymore.");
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
            log.Summarize($"It stays: the rule of its tracker doesn't let it go anymore. {record.Explanation}");
            return;
        }

        if (!look.IsComplete) throw await StaysAsync($"{source.Connection.Name} only gave a part of the files of {record.Name}, so it isn't known what else would go.");
        if (look.Link is not null) throw await StaysAsync($"{look.Link} is a link to it, so it stays.");
        if (record.Files.Any(file => file.UsedAt == file.Path)) throw await StaysAsync("The library uses these files straight from the folder of the torrent, so it stays.");
        if (TorrentJudge.SeenOf(record) != job.Seen) throw await StaysAsync($"What is known about {record.Name} changed since {(isAutomatic ? "the last check" : "it was chosen")}, so it stays. Look at it again first. This is known now: {record.Explanation}");

        // Its files as they were seen a moment ago, for what comes back. The other torrent with the same files can be gone by now.
        var files = record.Files.Where(file => file.FileId is not null).ToList();
        if (files.Any(file => FileFacts.Read(file.Path) is not { } facts || facts.FileId != file.FileId || facts.Links != file.Links)) throw new RemovalException($"Something is busy with the files of {record.Name}, so it stays for now.");
        var service = services.ToEndpoint(source.Connection);
        var withFiles = !record.SharesFiles;
        var hasBin = withFiles && await source.Integration.UsesRecycleBinAsync(service, ct);

        await log.InfoAsync(record.Files.OrderByDescending(file => file.SizeBytes).Take(200).Select(file => new ActivityLine(!withFiles ? "Stays, because another torrent has it as well" : file.UsedAt is null ? "Goes, nothing uses it anymore" : $"Goes here, and stays at {file.UsedAt}", file.Path, file.SizeBytes)));
        disk.Forget();
        await source.Integration.RemoveAsync(service, job.Hash, withFiles, ct);
        await log.InfoAsync($"{source.Connection.Name} removed the torrent{(withFiles ? " and its files" : ", and left the files")}");

        long freed = 0;
        if (withFiles && files.Count > 0)
        {
            var left = await WaitUntilGoneAsync(files.Select(file => file.Path).ToList(), ct);
            foreach (var file in left) await log.WarnAsync($"{source.Connection.Name} removed the torrent, but this file is still there", file, new FileInfo(file).Length);
            freed = hasBin ? 0 : files.Where(file => !left.Contains(file.Path)).GroupBy(file => file.FileId).Where(names => names.Count() >= names.First().Links).Sum(names => names.First().SizeBytes);
        }
        else if (withFiles)
        {
            await log.InfoAsync(disk.IsThere ? "Its files weren't found in the media folder, so this app can't see how much space came back" : "The media folder isn't connected to this app, so it can't see how much space came back");
        }

        if (freed > 0) await log.FreedAsync(freed);
        if (rule is { Auto.Confirmed: > 0 }) rule.Auto.Confirmed--;
        await db.SaveChangesAsync(ct);
        await ForgetAsync(record, ct);
        log.Summarize(freed > 0 ? $"{Text.Size(freed)} is free again. {record.Explanation}" : hasBin ? $"{source.Connection.Name} moved the files to the recycle bin of its disk, so they still take up space. {record.Explanation}" : $"This gave no space back. {record.Explanation}");
    }

    private Task ForgetAsync(TorrentRecord record, CancellationToken ct) => db.Torrents.Where(t => t.ServiceConnectionId == record.ServiceConnectionId && t.Hash == record.Hash).ExecuteDeleteAsync(ct);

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
