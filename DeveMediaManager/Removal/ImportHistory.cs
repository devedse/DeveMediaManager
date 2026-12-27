using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Removal;

/// <summary>Remembers which downloads Radarr and Sonarr imported, also after they forgot it themselves.</summary>
public sealed class ImportHistory(AppDbContext db, ServiceStore services)
{
    /// <summary>What Radarr and Sonarr know about downloads right now.</summary>
    /// <param name="Queue">The downloads they are waiting for or can't import, by the name the download client has for them.</param>
    /// <param name="Problem">Why not all of them could be read. Then "not imported" says nothing.</param>
    /// <param name="Newest">For every import that something else came in the place of, the one that is there now.</param>
    public sealed record State(ILookup<string, (int ConnectionId, QueueEntry Entry)> Queue, ILookup<string, ImportRecord> Imports, IReadOnlyList<(int ConnectionId, QueueEntry Entry)> All, IReadOnlyDictionary<long, ImportRecord> Newest, string? Problem)
    {
        /// <summary>The same for who doesn't know what it was asked for.</summary>
        public string? ProblemForPage => Problem is null ? null : $"{Problem} DeveMediaManager can't tell what still has to be imported.";
    }

    public async Task<State> ReadAsync(IActivityLog log, CancellationToken ct)
    {
        var queue = new List<(int ConnectionId, QueueEntry Entry)>();
        string? problem = null;
        foreach (var source in await services.GetAsync<ILibrarySource>(ct))
        {
            try
            {
                await SyncAsync(source, log, ct);
                queue.AddRange((await source.Integration.GetQueueAsync(services.ToEndpoint(source.Connection), ct)).Select(entry => (source.Connection.Id, entry)));
            }
            catch (ServiceException ex)
            {
                db.ChangeTracker.Clear();
                problem ??= ex.Message;
                await log.ErrorAsync($"{ex.Message} Unable to check what {source.Connection.Name} still has to import.");
            }
        }

        var all = await db.ImportRecords.AsNoTracking().ToListAsync(ct);
        var imports = all.Where(r => r.DownloadId is not null);
        return new State(queue.Where(q => q.Entry.DownloadId is not null).ToLookup(q => q.Entry.DownloadId!, StringComparer.OrdinalIgnoreCase), imports.ToLookup(r => r.DownloadId!, StringComparer.OrdinalIgnoreCase), queue, FindNewest(all), problem);
    }

    /// <summary>What was imported last for the same movie or episode, by the import that it replaced.</summary>
    internal static Dictionary<long, ImportRecord> FindNewest(IEnumerable<ImportRecord> all)
    {
        var newest = new Dictionary<long, ImportRecord>();
        foreach (var service in all.GroupBy(record => record.ServiceConnectionId))
        {
            // A service that was installed again counts from 1 again, and then the same number is another movie. A number that is
            // only a bit lower says nothing: two imports at the same moment can be the other way around.
            var (installation, last) = (0, 0L);
            var records = service.OrderBy(record => record.ImportedAt).ThenBy(record => record.ExternalId).Select(record =>
            {
                if (record.ExternalId < last / 2) installation++;
                last = record.ExternalId;
                return (Record: record, Installation: installation);
            }).ToList();
            foreach (var item in records.Where(record => record.Record.ItemId is not null).GroupBy(record => (record.Installation, record.Record.ItemId)))
            {
                var now = item.Last().Record;
                foreach (var (record, _) in item.Where(other => !string.Equals(other.Record.DownloadId, now.DownloadId, StringComparison.OrdinalIgnoreCase))) newest[record.Id] = now;
            }
        }

        return newest;
    }

    /// <summary>Adds what is new. Nothing is ever removed: that a title is gone from the service is when this matters most.</summary>
    public async Task SyncAsync(ConfiguredService<ILibrarySource> source, IActivityLog log, CancellationToken ct)
    {
        var id = source.Connection.Id;
        await FillAsync(source, ct);
        // With the date: a service that was installed again starts counting from 1.
        var known = (await db.ImportRecords.Where(r => r.ServiceConnectionId == id).Select(r => new { r.ExternalId, r.ImportedAt }).ToListAsync(ct)).Select(r => (r.ExternalId, r.ImportedAt)).ToHashSet();
        // The newest known one may have been removed there together with its title, so older ones count as well.
        var fresh = (await source.Integration.GetImportsAsync(services.ToEndpoint(source.Connection), (number, at) => known.Contains((number, at)), ct)).Where(entry => !known.Contains((entry.ExternalId, entry.ImportedAt))).ToList();
        if (fresh.Count == 0) return;
        db.ImportRecords.AddRange(fresh.Select(entry => new ImportRecord
        {
            ServiceConnectionId = id, ExternalId = entry.ExternalId, DownloadId = entry.DownloadId, SourceTitle = entry.SourceTitle, ImportedAt = entry.ImportedAt,
            FileName = entry.FilePath?.Split(['/', '\\']).LastOrDefault(), FilePath = entry.FilePath, ItemId = entry.ItemId
        }));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        if (known.Count == 0) await log.InfoAsync($"{source.Connection.Name}: {Text.Count(fresh.Count, "import")} in the history");
    }

    /// <summary>
    /// Versions up to 1.0.9 only kept the name of the file, and those up to 1.0.13 not what it became. That isn't enough for a
    /// torrent with two files of the same name, or to know what came in its place, so this once reads the rest. What the
    /// service forgot by now stays the way it is.
    /// </summary>
    private async Task FillAsync(ConfiguredService<ILibrarySource> source, CancellationToken ct)
    {
        var (id, setting) = (source.Connection.Id, $"ImportPaths:{source.Connection.Id}");
        if (await db.Settings.AnyAsync(s => s.Key == setting, ct)) return;
        var old = await db.ImportRecords.Where(r => r.ServiceConnectionId == id && ((r.FilePath == null && r.FileName != null) || r.ItemId == null)).ToListAsync(ct);
        if (old.Count > 0)
        {
            var entries = (await source.Integration.GetImportsAsync(services.ToEndpoint(source.Connection), (_, _) => false, ct)).DistinctBy(entry => (entry.ExternalId, entry.ImportedAt)).ToDictionary(entry => (entry.ExternalId, entry.ImportedAt), entry => entry);
            foreach (var record in old)
                if (entries.TryGetValue((record.ExternalId, record.ImportedAt), out var entry)) (record.FilePath, record.ItemId) = (record.FilePath ?? entry.FilePath, entry.ItemId);
        }

        await db.SetSettingAsync(setting, "read");
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}
