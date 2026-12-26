using System.Globalization;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>
/// Copies everything the pages need from the services into the local database. When a service can't be reached, what it
/// provided last time stays, so a short outage never makes it look like nobody watched anything.
/// </summary>
public sealed class LibrarySync(AppDbContext db, ServiceStore services, TimeProvider time)
{
    public const string SyncedAtSetting = "LibrarySyncedAt";
    private const int MaximumListedTitles = 50;

    public async Task RunAsync(IActivityLog log, CancellationToken ct)
    {
        var changes = await SyncLibrariesAsync(log, ct);
        var (serverItems, serversComplete) = await LoadMediaServersAsync(log, ct);
        var matcher = new MediaMatcher(await db.MediaItems.ToListAsync(ct), serverItems);
        matcher.ApplyAddedDates();
        await db.SaveChangesAsync(ct);

        var newPlays = await SyncPlaysAsync(log, ct);
        await MatchPlaysAsync(matcher, serversComplete, log, ct);
        await SyncRequestsAsync(matcher, await UnifyNamesAsync(ct), log, ct);

        await db.SetSettingAsync(SyncedAtSetting, time.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        var total = await db.MediaItems.SumAsync(m => m.SizeBytes, ct);
        var count = await db.MediaItems.CountAsync(ct);
        log.Summarize($"{Count(count, "title")}, {Size(total)}. {changes.Added} new, {changes.Removed} gone, {Count(newPlays, "new play")}.");
    }

    private async Task<(int Added, int Removed)> SyncLibrariesAsync(IActivityLog log, CancellationToken ct)
    {
        int added = 0, removed = 0;
        var sources = await services.GetAsync<ILibrarySource>(ct);
        if (sources.Count == 0) await log.WarnAsync("No library is connected yet. Add Radarr or Sonarr on the Services page.");

        foreach (var (source, service) in sources)
        {
            if (!await db.IsEnabledAsync(source.Kind == MediaKind.Movie ? FeatureCatalog.Movies : FeatureCatalog.Series, ct))
            {
                await log.InfoAsync($"{service.Name}: skipped, because its page is turned off");
                continue;
            }

            if (await TryAsync(log, () => source.GetLibraryAsync(service, ct), "The titles from the last sync stay.") is not { } all) continue;

            var entries = all.Where(e => e.SizeBytes > 0).DistinctBy(e => e.ExternalId).ToDictionary(e => e.ExternalId);
            var existing = await db.MediaItems.Include(m => m.Seasons).Where(m => m.ServiceConnectionId == service.Id).ToDictionaryAsync(m => m.ExternalId, ct);
            var isFirstSync = existing.Count == 0;
            var gone = existing.Values.Where(m => !entries.ContainsKey(m.ExternalId)).ToList();
            var fresh = entries.Values.Where(e => !existing.ContainsKey(e.ExternalId)).ToList();

            foreach (var entry in entries.Values)
            {
                if (!existing.TryGetValue(entry.ExternalId, out var item))
                {
                    item = new MediaItem { Kind = source.Kind, ServiceConnectionId = service.Id, ExternalId = entry.ExternalId, Title = entry.Title, SortTitle = entry.SortTitle };
                    db.MediaItems.Add(item);
                }

                Copy(entry, item);
            }

            db.MediaItems.RemoveRange(gone);
            await db.SaveChangesAsync(ct);

            await log.InfoAsync($"{service.Name}: {Count(entries.Count, source.Kind == MediaKind.Movie ? "movie" : "series", source.Kind == MediaKind.Movie ? "movies" : "series")} on disk", bytes: entries.Values.Sum(e => e.SizeBytes));
            if (!isFirstSync)
            {
                foreach (var entry in fresh.Take(MaximumListedTitles)) await log.InfoAsync($"New: {entry.Title}", entry.Path, entry.SizeBytes);
                foreach (var item in gone.Take(MaximumListedTitles)) await log.InfoAsync($"No longer in {service.Name}: {item.Title}", item.Path, item.SizeBytes);
            }

            added += fresh.Count;
            removed += gone.Count;
        }

        return (added, removed);
    }

    private static void Copy(LibraryEntry entry, MediaItem item)
    {
        item.Title = entry.Title;
        item.SortTitle = entry.SortTitle;
        item.Year = entry.Year;
        item.TmdbId = entry.TmdbId;
        item.TvdbId = entry.TvdbId;
        item.ImdbId = entry.ImdbId;
        item.Path = entry.Path;
        item.Quality = entry.Quality;
        item.Status = entry.Status;
        item.SizeBytes = entry.SizeBytes;
        item.AddedAt = entry.AddedAt;
        item.EpisodeCount = entry.EpisodeCount;
        item.EpisodeFileCount = entry.EpisodeFileCount;

        item.Seasons.RemoveAll(s => entry.Seasons.All(e => e.SeasonNumber != s.SeasonNumber));
        foreach (var season in entry.Seasons)
        {
            var stored = item.Seasons.FirstOrDefault(s => s.SeasonNumber == season.SeasonNumber);
            if (stored is null) item.Seasons.Add(stored = new MediaSeason { SeasonNumber = season.SeasonNumber });
            stored.SizeBytes = season.SizeBytes;
            stored.EpisodeCount = season.EpisodeCount;
            stored.EpisodeFileCount = season.EpisodeFileCount;
        }
    }

    private async Task<(List<MediaServerEntry> Items, bool Complete)> LoadMediaServersAsync(IActivityLog log, CancellationToken ct)
    {
        var items = new List<MediaServerEntry>();
        var servers = await services.GetAsync<IMediaServer>(ct);
        var complete = servers.Count > 0;
        foreach (var (server, service) in servers)
        {
            if (await TryAsync(log, () => server.GetItemsAsync(service, ct), "Plays stay linked as they were.") is { } found)
            {
                items.AddRange(found);
                await log.InfoAsync($"{service.Name}: {Count(found.Count, "title")}");
            }
            else
            {
                complete = false;
            }
        }

        return (items, complete);
    }

    private async Task<int> SyncPlaysAsync(IActivityLog log, CancellationToken ct)
    {
        var total = 0;
        foreach (var (source, service) in await services.GetAsync<IWatchHistorySource>(ct))
        {
            var latest = await db.MediaPlays.Where(p => p.ServiceConnectionId == service.Id).MaxAsync(p => (DateTime?)p.WatchedAt, ct);
            // Two days of overlap, because a play is only added once it ends and the service may use another time zone.
            if (await TryAsync(log, () => source.GetPlaysAsync(service, latest?.AddDays(-2), ct), "The watch history from the last sync stays.") is not { } plays) continue;

            var from = latest?.AddDays(-4) ?? DateTime.MinValue;
            var known = await db.MediaPlays.Where(p => p.ServiceConnectionId == service.Id && p.WatchedAt >= from).Select(p => p.ExternalId).ToHashSetAsync(ct);
            var fresh = plays.DistinctBy(p => p.ExternalId).Where(p => !known.Contains(p.ExternalId)).ToList();
            db.MediaPlays.AddRange(fresh.Select(p => new MediaPlay
            {
                ServiceConnectionId = service.Id,
                ExternalId = p.ExternalId,
                Kind = p.Kind,
                RatingKey = p.RatingKey,
                Title = p.Title,
                Year = p.Year,
                SeasonNumber = p.SeasonNumber,
                EpisodeNumber = p.EpisodeNumber,
                EpisodeTitle = p.EpisodeTitle,
                UserName = p.UserName,
                AccountName = p.AccountName,
                WatchedAt = p.WatchedAt,
                DurationSeconds = p.DurationSeconds,
                PercentComplete = p.PercentComplete,
                Completed = p.Completed
            }));
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await log.InfoAsync($"{service.Name}: {Count(fresh.Count, "new play")}");
            total += fresh.Count;
        }

        return total;
    }

    private async Task MatchPlaysAsync(MediaMatcher matcher, bool serversComplete, IActivityLog log, CancellationToken ct)
    {
        var groups = await db.MediaPlays.GroupBy(p => new { p.Kind, p.RatingKey, p.Title, p.Year, p.MediaItemId })
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var unmatched = 0;
        foreach (var group in groups)
        {
            var key = group.Key;
            // Without the media server only the title is left to go by, so an earlier match is the better one.
            var match = key.MediaItemId is not null && !serversComplete ? key.MediaItemId : matcher.FindPlayed(key.Kind, key.RatingKey, key.Title, key.Year);
            if (match is null) unmatched += group.Count;
            if (match == key.MediaItemId) continue;

            await db.MediaPlays.Where(p => p.Kind == key.Kind && p.RatingKey == key.RatingKey && p.Title == key.Title && p.Year == key.Year)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.MediaItemId, match), ct);
        }

        if (groups.Count > 0) await log.InfoAsync($"{Count(groups.Sum(g => g.Count), "play")} in total, {unmatched} of them of titles that aren't in the library anymore");
    }

    /// <summary>
    /// Services show the same person under different names, and names change. Without this, someone could seem to have
    /// never watched what they requested. Returns the name to use for every account: the one of the latest play.
    /// </summary>
    private async Task<Dictionary<string, string>> UnifyNamesAsync(CancellationToken ct)
    {
        var used = await db.MediaPlays.Where(p => p.AccountName != null).GroupBy(p => new { p.AccountName, p.UserName })
            .Select(g => new { AccountName = g.Key.AccountName!, g.Key.UserName, Last = g.Max(p => p.WatchedAt) }).ToListAsync(ct);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var account in used.OrderByDescending(u => u.Last))
        {
            if (names.TryAdd(account.AccountName, account.UserName) || names[account.AccountName] == account.UserName) continue;
            var name = names[account.AccountName];
            await db.MediaPlays.Where(p => p.AccountName == account.AccountName && p.UserName == account.UserName).ExecuteUpdateAsync(set => set.SetProperty(p => p.UserName, name), ct);
        }

        return names;
    }

    private async Task SyncRequestsAsync(MediaMatcher matcher, Dictionary<string, string> names, IActivityLog log, CancellationToken ct)
    {
        var sources = await services.GetAsync<IRequestSource>(ct);
        if (sources.Count == 0) return;

        var requests = new List<RequestEntry>();
        foreach (var (source, service) in sources)
        {
            // All or nothing: the requests are replaced as a whole.
            if (await TryAsync(log, () => source.GetRequestsAsync(service, ct), "The requests from the last sync stay.") is not { } found) return;
            requests.AddRange(found);
            await log.InfoAsync($"{service.Name}: {Count(found.Count, "request")}");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.MediaRequests.ExecuteDeleteAsync(ct);
        db.MediaRequests.AddRange(requests.OrderBy(r => r.RequestedAt).SelectMany(r => matcher.FindAll(r.Kind, r.TmdbId, r.TvdbId, null)
            .Select(item => new MediaRequest { MediaItemId = item.Id, UserName = names.GetValueOrDefault(r.AccountName ?? r.UserName, r.UserName), RequestedAt = r.RequestedAt })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<T?> TryAsync<T>(IActivityLog log, Func<Task<T>> load, string consequence) where T : class
    {
        try
        {
            return await load();
        }
        catch (ServiceException ex)
        {
            await log.ErrorAsync($"{ex.Message} {consequence}");
            return null;
        }
    }

    private static string Count(int count, string one, string? many = null) => $"{count.ToString("N0", CultureInfo.InvariantCulture)} {(count == 1 ? one : many ?? one + "s")}";

    internal static string Size(long bytes) => bytes >= 1L << 40
        ? (bytes / (double)(1L << 40)).ToString("0.0", CultureInfo.InvariantCulture) + " TB"
        : (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
}
