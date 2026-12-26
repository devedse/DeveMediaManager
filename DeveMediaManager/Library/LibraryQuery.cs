using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

public record LibraryDto(DateTime? SyncedAt, DateTime? HistoryStartsAt, IReadOnlyList<LibraryItemDto> Items);

/// <param name="MonthlyMinutes">Minutes watched in each of the last 12 calendar months, oldest first.</param>
public record LibraryItemDto(int Id, string Title, string SortTitle, int? Year, long SizeBytes, DateTime? AddedAt, string? Quality, string? Status, string? Path, string Server,
    int EpisodeCount, int EpisodeFileCount, DateTime? LastWatchedAt, int PlayCount, IReadOnlyList<int> MonthlyMinutes,
    IReadOnlyList<SeasonDto> Seasons, IReadOnlyList<WatcherDto> Watchers, IReadOnlyList<RequestDto> Requests);

public record SeasonDto(int Number, long SizeBytes, int EpisodeCount, int EpisodeFileCount, DateTime? LastWatchedAt);

/// <param name="Completed">Different episodes watched to the end; for a movie 1 when it was finished.</param>
/// <param name="BestPercent">How far this person got at most in one go.</param>
public record WatcherDto(string User, int Completed, int BestPercent, DateTime LastWatchedAt, IReadOnlyList<WatchedSeasonDto> Seasons);

public record WatchedSeasonDto(int Number, int Completed, DateTime LastWatchedAt);

public record RequestDto(string User, DateTime RequestedAt);

public record PlayDto(int? ItemId, string Title, int? Season, int? Episode, string? EpisodeTitle, string User, DateTime At, int Minutes, int Percent, bool Completed);

/// <summary>Builds what the Movies and Series pages show. All filtering happens in the browser, so this returns everything.</summary>
public sealed class LibraryQuery(AppDbContext db, TimeProvider time)
{
    public const int Months = 12;

    public async Task<LibraryDto> GetAsync(MediaKind kind, CancellationToken ct)
    {
        var items = await db.MediaItems.AsNoTracking().AsSplitQuery().Include(m => m.Seasons).Include(m => m.Requests).Include(m => m.ServiceConnection)
            .Where(m => m.Kind == kind).ToListAsync(ct);
        var plays = await db.MediaPlays.AsNoTracking().Where(p => p.Kind == kind && p.MediaItemId != null).ToListAsync(ct);

        // The same title can be in the library twice, e.g. in a second Radarr for 4K. Which copy someone watched is not
        // always known, so both show all plays: a copy must never look unwatched when it may not be.
        var groupOf = items.ToDictionary(i => i.Id, i => i.TmdbId is { } tmdb ? $"tmdb{tmdb}" : i.TvdbId is { } tvdb ? $"tvdb{tvdb}" : $"item{i.Id}");
        var playsOf = plays.Where(p => groupOf.ContainsKey(p.MediaItemId!.Value)).ToLookup(p => groupOf[p.MediaItemId!.Value]);

        var historyStartsAt = await db.MediaPlays.MinAsync(p => (DateTime?)p.WatchedAt, ct);
        var now = time.GetUtcNow().UtcDateTime;
        return new LibraryDto(await SyncWorker.GetSyncedAtAsync(db, ct), historyStartsAt, items.Select(i => ToDto(i, playsOf[groupOf[i.Id]].ToList(), now)).ToList());
    }

    /// <summary>Everything that was watched in the last year, including titles that are gone by now.</summary>
    public async Task<IReadOnlyList<PlayDto>> GetLastYearAsync(MediaKind kind, CancellationToken ct)
    {
        var from = time.GetUtcNow().UtcDateTime.Date.AddDays(-371); // 53 weeks, so a calendar can start on any day.
        return (await db.MediaPlays.AsNoTracking().Where(p => p.Kind == kind && p.WatchedAt >= from).OrderBy(p => p.WatchedAt).ToListAsync(ct)).Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<PlayDto>> GetPlaysAsync(int itemId, CancellationToken ct)
    {
        var item = await db.MediaItems.AsNoTracking().FirstOrDefaultAsync(m => m.Id == itemId, ct);
        if (item is null) return [];
        var copies = await db.MediaItems.Where(m => m.Id == itemId || (m.Kind == item.Kind && ((m.TmdbId != null && m.TmdbId == item.TmdbId) || (m.TmdbId == null && m.TvdbId != null && m.TvdbId == item.TvdbId))))
            .Select(m => (int?)m.Id).ToListAsync(ct);
        return (await db.MediaPlays.AsNoTracking().Where(p => copies.Contains(p.MediaItemId)).OrderBy(p => p.WatchedAt).ToListAsync(ct)).Select(ToDto).ToList();
    }

    internal static LibraryItemDto ToDto(MediaItem item, IReadOnlyCollection<MediaPlay> plays, DateTime now)
    {
        var watchers = plays.GroupBy(p => p.UserName).Select(user => new WatcherDto(user.Key, CountCompleted(user), user.Max(p => p.PercentComplete), user.Max(p => p.WatchedAt),
                user.Where(p => p.SeasonNumber is not null).GroupBy(p => p.SeasonNumber!.Value).OrderBy(s => s.Key)
                    .Select(s => new WatchedSeasonDto(s.Key, CountCompleted(s), s.Max(p => p.WatchedAt))).ToList()))
            .OrderByDescending(w => w.LastWatchedAt).ToList();

        var months = new int[Months];
        foreach (var play in plays)
        {
            var monthsAgo = (now.Year - play.WatchedAt.Year) * 12 + now.Month - play.WatchedAt.Month;
            if (monthsAgo is >= 0 and < Months) months[Months - 1 - monthsAgo] += Math.Max(1, play.DurationSeconds / 60);
        }

        var lastPerSeason = plays.Where(p => p.SeasonNumber is not null).GroupBy(p => p.SeasonNumber!.Value).ToDictionary(g => g.Key, g => g.Max(p => p.WatchedAt));
        return new LibraryItemDto(item.Id, item.Title, item.SortTitle, item.Year, item.SizeBytes, item.AddedAt, item.Quality, item.Status, item.Path, item.ServiceConnection!.Name,
            item.EpisodeCount, item.EpisodeFileCount, plays.Count == 0 ? null : plays.Max(p => p.WatchedAt), plays.Count, months,
            item.Seasons.Where(s => s.SizeBytes > 0).OrderBy(s => s.SeasonNumber)
                .Select(s => new SeasonDto(s.SeasonNumber, s.SizeBytes, s.EpisodeCount, s.EpisodeFileCount, lastPerSeason.TryGetValue(s.SeasonNumber, out var last) ? last : null)).ToList(),
            watchers, item.Requests.OrderBy(r => r.RequestedAt).Select(r => new RequestDto(r.UserName, r.RequestedAt)).ToList());
    }

    /// <summary>Counts an episode once, however often it was watched. A movie has no numbers, so it counts once as well.</summary>
    private static int CountCompleted(IEnumerable<MediaPlay> plays) => plays.Where(p => p.Completed).Select(p => (p.SeasonNumber, p.EpisodeNumber)).Distinct().Count();

    private static PlayDto ToDto(MediaPlay p) => new(p.MediaItemId, p.Title, p.SeasonNumber, p.EpisodeNumber, p.EpisodeTitle, p.UserName, p.WatchedAt, p.DurationSeconds / 60, p.PercentComplete, p.Completed);
}
