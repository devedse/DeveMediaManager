using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Removal;

/// <summary>For the Overview page: how full the disk is, what came back so far, and what can still come back.</summary>
public static class SpaceEndpoints
{
    private const int Months = 12;

    public record FreedDto(int Year, int Month, ActivityKind Kind, long Bytes);

    /// <param name="Count">How many things can go.</param>
    /// <param name="IsAuto">Whether they go by themselves. Not when some of them wait for someone.</param>
    public record ReadyDto(string Feature, int Count, long Bytes, bool IsAuto);
    public record SpaceDto(bool HasMedia, long FreeBytes, long TotalBytes, long FreedBytes, IReadOnlyList<FreedDto> Freed, IReadOnlyList<ReadyDto> Ready);

    public static void MapSpaceEndpoints(this RouteGroupBuilder api) => api.MapGet("/space", async (AppDbContext db, MediaDisk disk, TimeProvider time, CancellationToken ct) =>
    {
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone);
        var from = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1 - Months).AddDays(-1);
        var recent = await db.Activities.AsNoTracking().Where(a => a.BytesFreed > 0 && a.StartedAt >= from).Select(a => new { a.StartedAt, a.Kind, a.BytesFreed }).ToListAsync(ct);
        var freed = recent.Select(a => (At: TimeZoneInfo.ConvertTimeFromUtc(a.StartedAt, time.LocalTimeZone), a.Kind, a.BytesFreed)).GroupBy(a => (a.At.Year, a.At.Month, a.Kind)).Select(g => new FreedDto(g.Key.Year, g.Key.Month, g.Key.Kind, g.Sum(a => a.BytesFreed))).ToList();

        var torrents = await db.Torrents.AsNoTracking().Where(t => t.CanGo).Select(t => new { t.Tracker, t.FreesBytes }).ToListAsync(ct);
        var automatic = await db.TrackerRules.AsNoTracking().Where(r => r.Mode == RemovalMode.Auto).Select(r => r.Tracker).ToListAsync(ct);
        var leftovers = await db.Leftovers.AsNoTracking().Where(l => l.CanGo).Select(l => l.FreesBytes).ToListAsync(ct);
        var duplicates = await db.DuplicateSets.AsNoTracking().Where(d => d.State == DuplicateState.Found).Select(d => d.FreesBytes).ToListAsync(ct);
        async Task<bool> IsAutoAsync(FeatureDefinition feature) => (await db.GetSettingAsync(feature, ct)).Mode == RemovalMode.Auto;
        var ready = new List<ReadyDto>();
        if (await db.IsEnabledAsync(FeatureCatalog.Torrents, ct)) ready.Add(new("torrents", torrents.Count, torrents.Sum(t => t.FreesBytes), automatic.Count > 0 && torrents.All(t => automatic.Contains(t.Tracker!))));
        if (await db.IsEnabledAsync(FeatureCatalog.Leftovers, ct)) ready.Add(new("leftovers", leftovers.Count, leftovers.Sum(), await IsAutoAsync(FeatureCatalog.Leftovers)));
        if (await db.IsEnabledAsync(FeatureCatalog.Duplicates, ct)) ready.Add(new("duplicates", duplicates.Count, duplicates.Sum(), await IsAutoAsync(FeatureCatalog.Duplicates)));

        var (free, total) = disk.IsThere ? disk.GetSpace() : (0, 0);
        return new SpaceDto(disk.IsThere, free, total, await db.Activities.SumAsync(a => a.BytesFreed, ct), freed, ready);
    });
}
