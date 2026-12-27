using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>Keeps a copy of every poster, so the pages stay complete and fast when a service is slow or down.</summary>
public sealed class PosterStore(AppDbContext db, ServiceStore services)
{
    private const int AtOnce = 8;
    private const int MaximumSize = 5 << 20;

    /// <summary>Gets the posters that are new or changed.</summary>
    public async Task FetchMissingAsync(IActivityLog log, CancellationToken ct)
    {
        var missing = await db.MediaItems.AsNoTracking().Include(m => m.ServiceConnection)
            .Where(m => m.PosterVersion != null && !db.MediaPosters.Any(p => p.MediaItemId == m.Id && p.Version == m.PosterVersion)).ToListAsync(ct);
        int stored = 0, failed = 0;
        foreach (var group in missing.GroupBy(m => m.ServiceConnectionId))
        {
            foreach (var chunk in group.Chunk(AtOnce))
            {
                var posters = await Task.WhenAll(chunk.Select(item => DownloadAsync(item, ct)));
                await using (var transaction = await db.Database.BeginTransactionAsync(ct))
                {
                    foreach (var poster in posters.OfType<MediaPoster>()) await StoreAsync(poster, ct);
                    await transaction.CommitAsync(ct);
                }

                stored += posters.Count(poster => poster is not null);
                failed += posters.Count(poster => poster is null);
                if (posters.All(poster => poster is null) && failed >= AtOnce) break; // The service stopped answering. The next sync tries again.
            }
        }

        if (stored > 0) await log.InfoAsync($"{stored} {(stored == 1 ? "poster" : "posters")} saved");
        if (failed > 0) await log.InfoAsync($"Failed to download {failed} {(failed == 1 ? "poster" : "posters")}. The next sync will try again");
    }

    public async Task<MediaPoster?> GetAsync(int itemId, CancellationToken ct)
    {
        var item = await db.MediaItems.AsNoTracking().Include(m => m.ServiceConnection).FirstOrDefaultAsync(m => m.Id == itemId, ct);
        if (item?.PosterVersion is null) return null;
        var stored = await db.MediaPosters.AsNoTracking().FirstOrDefaultAsync(p => p.MediaItemId == itemId, ct);
        if (stored?.Version == item.PosterVersion || await DownloadAsync(item, ct) is not { } poster) return stored;
        await StoreAsync(poster, ct);
        return poster;
    }

    private async Task<MediaPoster?> DownloadAsync(MediaItem item, CancellationToken ct)
    {
        if (services.FindIntegration(item.ServiceConnection!.Type) is not IPosterSource source) return null;
        try
        {
            using var response = await source.GetPosterAsync(services.ToEndpoint(item.ServiceConnection), item, ct);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type?.StartsWith("image/", StringComparison.Ordinal) != true || response.Content.Headers.ContentLength > MaximumSize) return null;
            return new MediaPoster { MediaItemId = item.Id, Version = item.PosterVersion!, ContentType = type, Bytes = await response.Content.ReadAsByteArrayAsync(ct) };
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is ServiceException or HttpRequestException or IOException)
        {
            return null;
        }
    }

    private async Task StoreAsync(MediaPoster poster, CancellationToken ct)
    {
        // In one statement, because the page and the sync can store the same poster at the same time, or the title can be gone by now.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO MediaPosters (MediaItemId, Version, ContentType, Bytes)
            SELECT {poster.MediaItemId}, {poster.Version}, {poster.ContentType}, {poster.Bytes} WHERE EXISTS (SELECT 1 FROM MediaItems WHERE Id = {poster.MediaItemId})
            ON CONFLICT (MediaItemId) DO UPDATE SET Version = excluded.Version, ContentType = excluded.ContentType, Bytes = excluded.Bytes
            """, ct);
    }
}
