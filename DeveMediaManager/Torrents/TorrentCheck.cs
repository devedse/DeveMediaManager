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
public sealed class TorrentCheck(AppDbContext db, ServiceStore services, ImportHistory importHistory, LibraryFolders libraryFolders, TorrentReader reader, MediaDisk disk, ListState lists, JobQueue jobs, TimeProvider time)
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

        var inputs = await lists.GetInputsAsync(FeatureCatalog.Torrents, ct); // Before it looks: what changes in the meantime isn't in the list.
        var seen = new List<(ConfiguredService<ITorrentSource> Source, List<SeenTorrent> Torrents)>();
        string? problem = null;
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
                problem = ex.Message;
                await log.ErrorAsync($"{ex.Message} What was known about its torrents stays.");
            }
        }

        if (seen.Count == 0)
        {
            await lists.SetProblemAsync(FeatureCatalog.Torrents, problem);
            return;
        }

        // Without the torrents of a client that is down, files could look as if only one torrent has them.
        var (judge, library, imports) = await CreateJudgeAsync(seen.Count == sources.Count ? scan : null, seen.SelectMany(s => s.Torrents).ToList(), log, ct);
        var records = new List<TorrentRecord>();
        foreach (var (source, torrents) in seen)
        {
            var found = torrents.Select(judge.Judge).ToList();
            await StoreAsync(source.Connection.Id, found, ct);
            records.AddRange(found);
        }

        if (seen.Count == sources.Count) await lists.SetAsync(FeatureCatalog.Torrents, inputs);
        await lists.SetProblemAsync(FeatureCatalog.Torrents, problem ?? library?.Problem ?? imports.ProblemForPage);
        await log.InfoAsync(records.GroupBy(r => r.Use).OrderBy(g => g.Key).Select(g => new ActivityLine($"Torrents {Describe(g.Key)}: {Text.Number(g.Count())}", null, g.Sum(r => r.SizeBytes))));
        if (isOwnActivity) log.Summarize($"{Text.Count(records.Count, "torrent")}, {Text.Size(records.Sum(r => r.SizeBytes))}. {Text.Count(records.Count(r => r.CanGo), "can go", "can go")}, which gives back {Text.Size(records.Where(r => r.CanGo).Sum(r => r.FreesBytes))}.");
        await RunRulesAsync(log, ct);
    }

    private async Task<(TorrentJudge Judge, LibraryMap? Library, ImportHistory.State Imports)> CreateJudgeAsync(DiskScan? scan, IReadOnlyCollection<SeenTorrent> all, IActivityLog log, CancellationToken ct)
    {
        var imports = await importHistory.ReadAsync(log, ct);
        var library = scan is null ? null : await libraryFolders.FindAsync(scan, ct);
        var rules = await db.TrackerRules.AsNoTracking().ToDictionaryAsync(r => r.Tracker, ct);
        var options = await db.GetOptionsAsync<TorrentOptions>(FeatureCatalog.Torrents, ct);
        return (new TorrentJudge(scan, library, imports, all, rules, (long)(options.PartlyUsedGigabytes * (1L << 30)), time.GetUtcNow().UtcDateTime, time.LocalTimeZone), library, imports);
    }

    /// <param name="Link">A symbolic link to one of its files. Null when there is none.</param>
    public sealed record Look(TorrentRecord Record, bool IsComplete, string? Link);

    /// <summary>
    /// Judges one torrent again, with everything as it is right now. It is about to be removed, and since the last check the
    /// library can have started to use it, or another client can have the same files.
    /// </summary>
    /// <returns>Null when its client doesn't have it anymore.</returns>
    /// <exception cref="ServiceException">When one of the clients can't be read. Then nobody knows what those have.</exception>
    public async Task<Look?> LookAgainAsync(TorrentRecord known, IActivityLog log, CancellationToken ct)
    {
        reader.Forget(known);
        var scan = disk.IsThere ? await disk.RefreshAsync(known.Files.Select(file => file.Path).Where(Path.IsPathRooted), ct) : null;
        var all = new List<SeenTorrent>();
        foreach (var source in await services.GetAsync<ITorrentSource>(ct)) all.AddRange(await reader.ReadAsync(source, scan, ct));
        if (all.FirstOrDefault(torrent => torrent.ConnectionId == known.ServiceConnectionId && torrent.Entry.ExternalId == known.Hash) is not { } now) return null;
        var (judge, library, _) = await CreateJudgeAsync(scan, all, log, ct);
        return new Look(judge.Judge(now), now.IsComplete, now.Files.Select(file => file.Here is null ? null : library!.FindSymbolicLink(scan!, file.Here.Path)).FirstOrDefault(link => link is not null));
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

    /// <summary>Remembers what was found out about one torrent, so the page tells why it stays.</summary>
    public async Task StoreAsync(TorrentRecord record, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.Torrents.Where(t => t.ServiceConnectionId == record.ServiceConnectionId && t.Hash == record.Hash).ExecuteDeleteAsync(ct) == 0) return;
        db.ChangeTracker.Clear();
        db.Torrents.Add(record);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task StoreAsync(int connectionId, List<TorrentRecord> found, CancellationToken ct)
    {
        var titles = (await db.AllMediaItems.Select(m => m.Id).ToListAsync(ct)).ToHashSet();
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

    public static Job CreateJob(TorrentRecord torrent, bool isAutomatic, string triggeredBy, string group) => JobQueue.Create(JobKind.RemoveTorrent, new TorrentRemover.Payload(torrent.ServiceConnectionId, torrent.Hash, torrent.Name, isAutomatic ? torrent.Tracker : null, TorrentJudge.SeenOf(torrent)),
        $"Remove the torrent {torrent.Name}", isAutomatic ? torrent.Explanation : $"Chosen by hand. {torrent.Explanation}", triggeredBy, group);
}
