using System.Globalization;
using DeveMediaManager.Data;
using DeveMediaManager.Features;
using DeveMediaManager.Removal;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <param name="HistoryStartsAt">From when on it is known what people watched. That is now, when a server has no history at all.</param>
/// <param name="WithoutHistory">The media servers that don't know of anything that was watched on them.</param>
public record LibraryDto(DateTime? HistoryStartsAt, IReadOnlyList<string> WithoutHistory, int MinimumPercent, IReadOnlyList<LibraryItemDto> Items);

/// <param name="MonthlyMinutes">Minutes watched in each of the last 12 calendar months, oldest first.</param>
/// <param name="Poster">The version of the poster, for its address. Null when there is none.</param>
public record LibraryItemDto(int Id, string Title, string SortTitle, int? Year, long SizeBytes, DateTime? AddedAt, string? Quality, string? Status, string? Path, string Server, string? Library,
    bool? Monitored, IReadOnlyList<string> Genres, IReadOnlyList<string> Tags, IReadOnlyList<string> Languages, double? Rating, int? RuntimeMinutes, string? Certification, string? Studio, int? Resolution, string? VideoCodec,
    string? Poster, int? TmdbId, int? TvdbId, string? ImdbId, int EpisodeCount, int EpisodeFileCount, DateTime? LastWatchedAt, int PlayCount, IReadOnlyList<int> MonthlyMinutes,
    IReadOnlyList<SeasonDto> Seasons, IReadOnlyList<WatcherDto> Watchers, IReadOnlyList<RequestDto> Requests)
{
    /// <summary>Has to come back with what someone does with it, so nothing happens to what they didn't see. See TitleKey.</summary>
    public string Seen { get; init; } = "";

    /// <summary>For a series: when its newest episode came in. Null when that isn't known.</summary>
    public DateTime? NewestEpisodeAt { get; init; }

    /// <summary>When something of it came in for the last time. Null when that isn't known.</summary>
    public DateTime? LastAddedAt { get; init; }

    public Doubt? Doubt { get; init; }

    /// <summary>The rules that have to leave it alone. 0 stands for every rule, and then nobody can remove it by hand either.</summary>
    public IReadOnlyList<int> KeptFrom { get; init; } = [];
}

public record SeasonDto(int Number, long SizeBytes, int EpisodeCount, int EpisodeFileCount, DateTime? LastWatchedAt);

/// <param name="Completed">Different episodes that are on disk and were watched to the end; for a movie 1 when it was finished.</param>
/// <param name="CompletedGone">The same for episodes that are not on disk anymore.</param>
/// <param name="BestPercent">How far this person got at most in one go.</param>
/// <param name="OnlyMarked">True when this person marked it as watched in the media server, without playing anything.</param>
public record WatcherDto(string User, int Completed, int CompletedGone, int BestPercent, bool OnlyMarked, DateTime LastWatchedAt, IReadOnlyList<WatchedSeasonDto> Seasons);

public record WatchedSeasonDto(int Number, int Completed, int CompletedGone, DateTime LastWatchedAt);

/// <param name="Seasons">Which seasons were asked for. Empty for a movie.</param>
public record RequestDto(string User, DateTime RequestedAt, IReadOnlyList<int> Seasons);

/// <param name="Counts">False when it was stopped too soon to count as watching.</param>
public record PlayDto(int? ItemId, string Title, int? Season, int? Episode, string? EpisodeTitle, string User, DateTime At, int Minutes, int Percent, bool Completed, bool Counts, bool IsMarked);

/// <summary>Builds what the Movies and Series pages show. All filtering happens in the browser, so this returns everything.</summary>
public sealed class LibraryQuery(AppDbContext db, TimeProvider time)
{
    public const int Months = 12;

    /// <param name="timeZone">The time zone of the user, e.g. "Europe/London", because that decides in which month something was watched.</param>
    public async Task<LibraryDto> GetAsync(MediaKind kind, string? timeZone, CancellationToken ct)
    {
        var minimum = await db.GetMinimumPercentAsync(FeatureCatalog.For(kind), ct);
        var all = await db.AllMediaItems.AsNoTracking().AsSplitQuery().Include(m => m.Seasons).Include(m => m.Requests).Include(m => m.ServiceConnection).Where(m => m.Kind == kind).ToListAsync(ct);
        var items = all.Where(m => !m.IsLeftOut).ToList();
        var plays = await db.MediaPlays.AsNoTracking().Where(p => p.Kind == kind && p.MediaItemId != null && !p.IsDuplicate && (p.Completed || p.PercentComplete >= minimum))
            .Select(p => new Play(p.MediaItemId!.Value, p.ServiceConnectionId, p.GroupId ?? -p.Id, p.Person, p.SeasonNumber, p.EpisodeNumber, p.WatchedAt, p.DurationSeconds, p.PercentComplete, p.Completed, p.IsMarked)).ToListAsync(ct);

        // The same title can be in the library twice, e.g. in a second Radarr for 4K. Which copy someone watched is not
        // always known, so both show all plays: a copy must never look unwatched when it may not be.
        // Also when the other one is in a library that was left out.
        var groupOf = all.ToDictionary(i => i.Id, i => i.TmdbId is { } tmdb ? $"tmdb{tmdb}" : i.TvdbId is { } tvdb ? $"tvdb{tvdb}" : $"item{i.Id}");
        var playsOf = plays.Where(p => groupOf.ContainsKey(p.ItemId)).ToLookup(p => groupOf[p.ItemId]);

        var (historyStartsAt, withoutHistory) = await FindHistoryStartAsync(items, ct);
        var zone = timeZone is not null && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found) ? found : TimeZoneInfo.Utc;
        var now = TimeZoneInfo.ConvertTimeFromUtc(time.GetUtcNow().UtcDateTime, zone);
        var excluded = new ExcludedTitles(await db.KeptTitles.AsNoTracking().Where(k => k.Kind == kind).ToListAsync(ct));
        return new LibraryDto(historyStartsAt, withoutHistory, minimum, items.Select(i => ToDto(i, playsOf[groupOf[i.Id]].ToList(), now, zone) with { Seen = TitleKey.SeenOf(i), KeptFrom = excluded.Find(i).Select(k => k.RuleId).Distinct().ToList() }).ToList());
    }

    /// <summary>
    /// From when on it is known what people watched. What someone only marked as watched says nothing about that: after a new
    /// installation of the media server those come back with their old dates, and the rest of the history doesn't.
    /// </summary>
    private async Task<(DateTime? Start, IReadOnlyList<string> Without)> FindHistoryStartAsync(List<MediaItem> items, CancellationToken ct)
    {
        var starts = await db.MediaPlays.Where(p => !p.IsMarked).GroupBy(p => p.ServiceConnectionId).Select(g => new { Id = g.Key, At = g.Min(p => p.WatchedAt) }).ToListAsync(ct);
        var connections = await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);
        var servers = connections.Select(c => c.ServerId).OfType<string>().Distinct().ToList();
        string ServerOf(int id) => connections.FirstOrDefault(c => c.Id == id)?.ServerId ?? (servers.Count == 1 ? servers[0] : "");
        // A media server and the service that watches it add to each other. With two servers, the shortest history is what counts.
        var startOf = starts.GroupBy(s => ServerOf(s.Id)).ToDictionary(server => server.Key, server => server.Min(s => s.At));

        // Of a server without any history nobody knows what was watched on it, so there it only starts now.
        var used = items.SelectMany(item => item.ServerKeys).Select(key => int.Parse(key[..key.IndexOf(':')], CultureInfo.InvariantCulture)).Concat(items.Where(item => item.ServiceConnection!.ServerId is not null).Select(item => item.ServiceConnectionId)).ToHashSet();
        var without = connections.Where(c => used.Contains(c.Id) && !startOf.ContainsKey(ServerOf(c.Id))).Select(c => c.Name).ToList();
        return (without.Count > 0 ? time.GetUtcNow().UtcDateTime : startOf.Count > 0 ? startOf.Values.Max() : null, without);
    }

    /// <summary>Everything that was watched in the last year, including titles that are gone by now.</summary>
    public async Task<IReadOnlyList<PlayDto>> GetLastYearAsync(MediaKind kind, CancellationToken ct)
    {
        var minimum = await db.GetMinimumPercentAsync(FeatureCatalog.For(kind), ct);
        var from = time.GetUtcNow().UtcDateTime.Date.AddDays(-372); // 53 weeks, so a calendar can start on any day, and a day for the time zone.
        var plays = await db.MediaPlays.AsNoTracking().Where(p => p.Kind == kind && p.WatchedAt >= from && !p.IsDuplicate && !p.IsMarked && (p.Completed || p.PercentComplete >= minimum) && !db.AllMediaItems.Any(m => m.Id == p.MediaItemId && m.IsLeftOut)).OrderBy(p => p.WatchedAt).ToListAsync(ct);
        return plays.Select(p => ToDto(p, minimum)).ToList();
    }

    public async Task<IReadOnlyList<PlayDto>> GetPlaysAsync(int itemId, CancellationToken ct)
    {
        var item = await db.MediaItems.AsNoTracking().FirstOrDefaultAsync(m => m.Id == itemId, ct);
        if (item is null) return [];
        var minimum = await db.GetMinimumPercentAsync(FeatureCatalog.For(item.Kind), ct);
        var copies = await db.AllMediaItems.Where(m => m.Id == itemId || (m.Kind == item.Kind && ((m.TmdbId != null && m.TmdbId == item.TmdbId) || (m.TmdbId == null && item.TmdbId == null && m.TvdbId != null && m.TvdbId == item.TvdbId))))
            .Select(m => (int?)m.Id).ToListAsync(ct);
        return (await db.MediaPlays.AsNoTracking().Where(p => copies.Contains(p.MediaItemId) && !p.IsDuplicate).OrderBy(p => p.WatchedAt).ToListAsync(ct)).Select(p => ToDto(p, minimum)).ToList();
    }

    internal sealed record Play(int ItemId, int ConnectionId, long GroupId, string Person, int? Season, int? Episode, DateTime WatchedAt, int DurationSeconds, int Percent, bool Completed, bool IsMarked);

    internal static LibraryItemDto ToDto(MediaItem item, IReadOnlyCollection<Play> plays, DateTime now, TimeZoneInfo zone)
    {
        // Null means that it isn't known which episodes are there. Then all of them count.
        var onDisk = item.Seasons.Where(s => s.EpisodeFileCount > 0).All(s => s.EpisodesOnDisk.Count > 0) ? item.Seasons.SelectMany(s => s.EpisodesOnDisk.Select(e => ((int?)s.SeasonNumber, (int?)e))).ToHashSet() : null;
        (int Here, int Gone) CountCompleted(IEnumerable<Play> watched)
        {
            // Counts an episode once, however often it was watched. A movie has no numbers, so it counts once as well.
            var episodes = watched.Where(p => p.Completed).Select(p => (p.Season, p.Episode)).Distinct().ToList();
            var here = item.Kind == MediaKind.Movie || onDisk is null ? episodes.Count : episodes.Count(onDisk.Contains);
            return (here, episodes.Count - here);
        }

        var watchers = plays.GroupBy(p => p.Person).Select(person =>
        {
            var completed = CountCompleted(person);
            return new WatcherDto(person.Key, completed.Here, completed.Gone, person.Max(p => p.Percent), person.All(p => p.IsMarked), person.Max(p => p.WatchedAt), person.Where(p => p.Season is not null).GroupBy(p => p.Season!.Value).OrderBy(s => s.Key).Select(season =>
            {
                var ofSeason = CountCompleted(season);
                return new WatchedSeasonDto(season.Key, ofSeason.Here, ofSeason.Gone, season.Max(p => p.WatchedAt));
            }).ToList());
        }).OrderByDescending(w => w.LastWatchedAt).ToList();

        var months = new int[Months];
        foreach (var play in plays.Where(p => !p.IsMarked))
        {
            var at = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(play.WatchedAt, DateTimeKind.Utc), zone);
            var monthsAgo = (now.Year - at.Year) * 12 + now.Month - at.Month;
            if (monthsAgo is >= 0 and < Months) months[Months - 1 - monthsAgo] += Minutes(play.DurationSeconds, play.Completed ? item.RuntimeMinutes : null);
        }

        var lastPerSeason = plays.Where(p => p.Season is not null).GroupBy(p => p.Season!.Value).ToDictionary(g => g.Key, g => g.Max(p => p.WatchedAt));
        return new LibraryItemDto(item.Id, item.Title, item.SortTitle, item.Year, item.SizeBytes, item.AddedAt, item.Quality, item.Status, item.Path, item.ServiceConnection!.Name, item.Library,
            item.Monitored, item.Genres, item.Tags, item.Languages, item.Rating, item.RuntimeMinutes, item.Certification, item.Studio, item.Resolution, item.VideoCodec,
            item.PosterVersion is null ? null : Hash(item.PosterVersion), item.TmdbId, item.TvdbId, item.ImdbId,
            item.EpisodeCount, item.EpisodeFileCount, plays.Count == 0 ? null : plays.Max(p => p.WatchedAt), plays.Where(p => !p.IsMarked).Select(p => (p.ConnectionId, p.GroupId)).Distinct().Count(), months,
            item.Seasons.Where(s => s.SizeBytes > 0).OrderBy(s => s.SeasonNumber).Select(s => new SeasonDto(s.SeasonNumber, s.SizeBytes, s.EpisodeCount, s.EpisodeFileCount, lastPerSeason.TryGetValue(s.SeasonNumber, out var last) ? last : null)).ToList(),
            watchers, item.Requests.OrderBy(r => r.RequestedAt).Select(r => new RequestDto(r.Person, r.RequestedAt, r.Seasons)).ToList())
        {
            Doubt = item.Doubt,
            NewestEpisodeAt = item.NewestEpisodeAt,
            LastAddedAt = item.Kind == MediaKind.Movie ? item.AddedAt : item.NewestEpisodeAt is { } newest ? item.AddedAt > newest ? item.AddedAt : newest : null
        };
    }

    /// <summary>A media server only knows that something was watched to the end, not how long that took. Then its length is the best guess.</summary>
    private static int Minutes(int seconds, int? runtime) => seconds > 0 ? Math.Max(1, seconds / 60) : runtime ?? 1;

    private static string Hash(string version) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(version)))[..12];

    private static PlayDto ToDto(MediaPlay p, int minimum) =>
        new(p.MediaItemId, p.Title, p.SeasonNumber, p.EpisodeNumber, p.EpisodeTitle, p.Person, p.WatchedAt, p.DurationSeconds / 60, p.PercentComplete, p.Completed, p.Completed || p.PercentComplete >= minimum, p.IsMarked);
}
