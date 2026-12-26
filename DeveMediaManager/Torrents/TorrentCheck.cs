using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Torrents;

/// <summary>Looks for every torrent which of its files are still used, and by what.</summary>
public sealed class TorrentCheck(AppDbContext db, ServiceStore services, ImportHistory importHistory, LibraryFolders libraryFolders, TorrentReader reader, MediaDisk disk, JobQueue jobs, TimeProvider time)
{
    public static string GroupOf(string tracker) => $"tracker:{tracker}";

    /// <param name="isOwnActivity">False when it is a part of the sync.</param>
    public async Task RunAsync(IActivityLog log, bool isOwnActivity, CancellationToken ct)
    {
        var sources = await services.GetAsync<ITorrentSource>(ct);
        if (sources.Count == 0 || !await db.IsEnabledAsync(FeatureCatalog.Torrents, ct))
        {
            if (isOwnActivity) log.Summarize(sources.Count == 0 ? "Nothing to do: no torrent client is connected." : "Nothing to do: the Torrents page is turned off.");
            return;
        }

        var seen = new List<(ConfiguredService<ITorrentSource> Source, List<SeenTorrent> Torrents)>();
        var scan = disk.IsThere ? await disk.ScanAsync(ct) : null;
        if (scan is null) await log.InfoAsync("The media folder isn't connected to this app, so it can't see what still uses the torrents");
        foreach (var source in sources)
        {
            try
            {
                seen.Add((source, await reader.ReadAsync(source, scan, ct)));
            }
            catch (ServiceException ex)
            {
                db.ChangeTracker.Clear();
                await log.ErrorAsync($"{ex.Message} What was known about its torrents stays.");
            }
        }

        if (seen.Count == 0) return;
        var imports = await importHistory.ReadAsync(log, ct);
        var library = scan is null ? null : await libraryFolders.FindAsync(scan, ct);
        var rules = await db.TrackerRules.AsNoTracking().ToDictionaryAsync(r => r.Tracker, ct);
        var options = await db.GetOptionsAsync<TorrentOptions>(FeatureCatalog.Torrents, ct);
        // Without the torrents of a client that is down, files could look as if only one torrent has them.
        var judge = new TorrentJudge(seen.Count == sources.Count ? scan : null, library, imports, seen.SelectMany(s => s.Torrents).ToList(), rules, (long)(options.PartlyUsedGigabytes * (1L << 30)), time.GetUtcNow().UtcDateTime);
        var records = new List<TorrentRecord>();
        foreach (var (source, torrents) in seen)
        {
            var found = torrents.Select(judge.Judge).ToList();
            await StoreAsync(source.Connection.Id, found, ct);
            records.AddRange(found);
        }

        await log.InfoAsync(records.GroupBy(r => r.Use).OrderBy(g => g.Key).Select(g => new ActivityLine($"Torrents {Describe(g.Key)}: {Text.Number(g.Count())}", null, g.Sum(r => r.SizeBytes))));
        if (isOwnActivity) log.Summarize($"{Text.Count(records.Count, "torrent")}, {Text.Size(records.Sum(r => r.SizeBytes))}. {Text.Count(records.Count(r => r.CanGo), "can go", "can go")}, which gives back {Text.Size(records.Where(r => r.CanGo).Sum(r => r.FreesBytes))}.");
        await RunRulesAsync(log, ct);
    }

    private static string Describe(TorrentUse use) => use switch
    {
        TorrentUse.Downloading => "that are not finished",
        TorrentUse.WaitingForImport => "that wait to be imported",
        TorrentUse.InUse => "in use",
        TorrentUse.PartlyInUse => "partly in use",
        TorrentUse.NoLongerNeeded => "that are no longer needed",
        TorrentUse.NeverImported => "that were never imported",
        _ => "that nothing is known about"
    };

    private async Task StoreAsync(int connectionId, List<TorrentRecord> found, CancellationToken ct)
    {
        var titles = (await db.MediaItems.Select(m => m.Id).ToListAsync(ct)).ToHashSet();
        foreach (var record in found.Where(record => record.MediaItemId is { } title && !titles.Contains(title))) record.MediaItemId = null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Torrents.Where(t => t.ServiceConnectionId == connectionId).ExecuteDeleteAsync(ct);
        db.Torrents.AddRange(found);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>Makes a job for everything that the automatic rules let go.</summary>
    public async Task RunRulesAsync(IActivityLog? log, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var rule in await db.TrackerRules.Where(r => r.Mode == RemovalMode.Auto && r.Auto.PausedBecause == null).ToListAsync(ct))
        {
            var all = await db.Torrents.AsNoTracking().Where(t => t.Tracker == rule.Tracker).ToListAsync(ct);
            var ready = all.Where(t => t.CanGo).OrderByDescending(t => t.FreesBytes).ToList();
            rule.Auto.LastRunAt = now;
            if (ready.Count > rule.Auto.MostAtOnce(all.Count))
            {
                rule.Auto.PausedBecause = $"Suddenly {Text.Count(ready.Count, "torrent")} can go, while no more than {Text.Number(rule.Auto.MostAtOnce(all.Count))} at once is normal. Look at the list, and turn it on again if it is right.";
                if (log is not null) await log.WarnAsync($"The rule for {rule.Tracker} is paused. {rule.Auto.PausedBecause}");
            }
            else
            {
                rule.Auto.Lower(ready.Count);
                await jobs.AddAutomaticAsync(ready.Select(torrent => CreateJob(torrent, true, ActivityStart.Schedule, GroupOf(rule.Tracker))).ToList(), ct);
            }

            await db.SaveChangesAsync(ct);
        }
    }

    public static Job CreateJob(TorrentRecord torrent, bool isAutomatic, string triggeredBy, string group) => JobQueue.Create(JobKind.RemoveTorrent, new TorrentRemover.Payload(torrent.ServiceConnectionId, torrent.Hash, torrent.Name, isAutomatic),
        $"Remove the torrent {torrent.Name}", isAutomatic ? torrent.Explanation : $"Chosen by hand. {torrent.Explanation}", triggeredBy, group);
}
