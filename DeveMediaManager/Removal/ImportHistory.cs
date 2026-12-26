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
    public sealed record State(ILookup<string, (int ConnectionId, QueueEntry Entry)> Queue, ILookup<string, ImportRecord> Imports, IReadOnlyList<(int ConnectionId, QueueEntry Entry)> All, string? Problem);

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
                await log.ErrorAsync($"{ex.Message} So it isn't known what {source.Connection.Name} still has to import.");
            }
        }

        var imports = await db.ImportRecords.AsNoTracking().Where(r => r.DownloadId != null).ToListAsync(ct);
        return new State(queue.Where(q => q.Entry.DownloadId is not null).ToLookup(q => q.Entry.DownloadId!, StringComparer.OrdinalIgnoreCase), imports.ToLookup(r => r.DownloadId!, StringComparer.OrdinalIgnoreCase), queue, problem);
    }

    /// <summary>Adds what is new. Nothing is ever removed: that a title is gone from the service is when this matters most.</summary>
    public async Task SyncAsync(ConfiguredService<ILibrarySource> source, IActivityLog log, CancellationToken ct)
    {
        var id = source.Connection.Id;
        // With the date: a service that was installed again starts counting from 1.
        var known = (await db.ImportRecords.Where(r => r.ServiceConnectionId == id).Select(r => new { r.ExternalId, r.ImportedAt }).ToListAsync(ct)).Select(r => (r.ExternalId, r.ImportedAt)).ToHashSet();
        // The newest known one may have been removed there together with its title, so older ones count as well.
        var fresh = (await source.Integration.GetImportsAsync(services.ToEndpoint(source.Connection), (number, at) => known.Contains((number, at)), ct)).Where(entry => !known.Contains((entry.ExternalId, entry.ImportedAt))).ToList();
        if (fresh.Count == 0) return;
        db.ImportRecords.AddRange(fresh.Select(entry => new ImportRecord
        {
            ServiceConnectionId = id, ExternalId = entry.ExternalId, DownloadId = entry.DownloadId, SourceTitle = entry.SourceTitle, ImportedAt = entry.ImportedAt,
            FileName = entry.FilePath?.Split(['/', '\\']).LastOrDefault()
        }));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        if (known.Count == 0) await log.InfoAsync($"{source.Connection.Name}: {Text.Count(fresh.Count, "import")} in its history");
    }
}
