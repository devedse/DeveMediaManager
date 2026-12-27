using System.Globalization;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>
/// Copies everything the pages need from the services into the local database. When a service can't be reached, or gives
/// an answer that can't be right, what it provided last time stays: a problem elsewhere must never make it look as if
/// titles are gone or as if nobody watched them.
/// </summary>
public sealed class LibrarySync(AppDbContext db, ServiceStore services, ServiceChecker checker, PosterStore posters, ImportHistory imports, ListState lists, TimeProvider time)
{
    public const string SyncedAtSetting = "LibrarySyncedAt";
    public const string AttemptedAtSetting = "LibraryAttemptedAt";
    private const int RequestsAtOnce = 6;

    /// <summary>From this number of plays on, losing a big part of them at once is seen as a mistake.</summary>
    private const int ManyPlays = 20;

    private readonly Dictionary<int, string> _problems = [];
    private readonly Dictionary<int, DateTime?> _ownAddedDates = [];
    private readonly HashSet<MediaKind> _incompleteKinds = [];

    /// <summary>What Radarr and Sonarr have without files. The media server may still have those.</summary>
    private readonly List<MediaItem> _withoutFiles = [];

    public async Task RunAsync(IActivityLog log, CancellationToken ct)
    {
        await db.SetSettingAsync(AttemptedAtSetting, Now());
        var kinds = new HashSet<MediaKind>();
        if (await db.IsEnabledAsync(FeatureCatalog.Movies, ct)) kinds.Add(MediaKind.Movie);
        if (await db.IsEnabledAsync(FeatureCatalog.Series, ct)) kinds.Add(MediaKind.Series);
        if (kinds.Count == 0)
        {
            log.Summarize("Nothing to do: the Movies and Series pages are both turned off.");
            return;
        }

        if (kinds.Count == 1) await log.InfoAsync($"Only {(kinds.Contains(MediaKind.Movie) ? "movies" : "series")}, because the other page is turned off");
        await checker.CheckAllAsync(ct);
        var inputs = new Dictionary<MediaKind, string>(); // What someone changes from here on isn't part of what this finds.
        foreach (var kind in kinds) inputs[kind] = await lists.GetInputsAsync(FeatureCatalog.For(kind), ct);

        var (added, removed) = await SyncLibrariesAsync(kinds, log, ct);
        var servers = await SyncMediaServersAsync(kinds, log, ct);
        added += servers.Added;
        removed += servers.Removed;
        await ServerLibraries.MarkAsync(db, ct);
        await UpdateExcludedAsync(ct);
        var newPlays = await SyncPlaysAsync(kinds, log, ct);
        await SyncRequestsAsync(kinds, log, ct);
        var loose = await MatchPlaysAsync(kinds, servers, log, ct);
        await MarkDoubtsAsync(kinds, servers.Lost, loose, ct);

        var detailedSources = (await services.GetAsync<IWatchHistorySource>(ct)).Where(s => s.Integration.IsDetailed).Select(s => s.Connection.Id).ToHashSet();
        await People.UnifyAsync(db, detailedSources, ct);
        await MarkDuplicatesAsync(detailedSources, log, ct);
        await FinishAsync(ct);
        var failing = (await db.ServiceConnections.AsNoTracking().ToListAsync(ct)).Where(c => _problems.ContainsKey(c.Id)).ToList();
        foreach (var (kind, value) in inputs)
            if (!failing.Any(c => lists.IsAbout(c, FeatureCatalog.For(kind)))) await lists.SetAsync(FeatureCatalog.For(kind), value);

        var total = await db.MediaItems.Where(m => kinds.Contains(m.Kind)).SumAsync(m => m.SizeBytes, ct);
        var count = await db.MediaItems.CountAsync(m => kinds.Contains(m.Kind), ct);
        var failed = _problems.Count == 0 ? "" : $" {string.Join(" and ", await db.ServiceConnections.Where(c => _problems.Keys.Contains(c.Id)).Select(c => c.Name).ToListAsync(ct))} could not be read.";
        log.Summarize($"{Count(count, "title")}, {Size(total)}. {Number(added)} new, {Number(removed)} gone, {Count(newPlays, "new play")}.{failed}");
        await posters.FetchMissingAsync(log, ct);
    }

    private async Task<(int Added, int Removed)> SyncLibrariesAsync(HashSet<MediaKind> kinds, IActivityLog log, CancellationToken ct)
    {
        int added = 0, removed = 0;
        foreach (var source in await services.GetAsync<ILibrarySource>(ct))
        {
            var (kind, name, id) = (source.Integration.Kind, source.Connection.Name, source.Connection.Id);
            if (!kinds.Contains(kind)) continue;

            var existing = await db.AllMediaItems.Include(m => m.Seasons).Where(m => m.ServiceConnectionId == id).ToDictionaryAsync(m => m.ExternalId, ct);
            var entries = await ReadAsync(source, log, "The titles from the last sync stay.", async service =>
            {
                var all = (await source.Integration.GetLibraryAsync(service, ct)).DistinctBy(e => e.ExternalId).ToList();
                var onDisk = all.Where(e => e.SizeBytes > 0).ToDictionary(e => e.ExternalId);
                if (onDisk.Count == 0 && existing.Count > 0) throw SuddenlyEmpty(name, Titles(existing.Count, kind));
                var ids = all.Select(e => e.ExternalId).ToHashSet();
                await CheckMissingAsync(source, service, existing.Values.Where(m => !ids.Contains(m.ExternalId)), ct);
                foreach (var entry in all.Where(e => e.SizeBytes <= 0))
                {
                    var item = new MediaItem { Id = _withoutFiles.Count + 1, Kind = kind, Title = entry.Title, SortTitle = entry.SortTitle };
                    Copy(entry, item);
                    _withoutFiles.Add(item);
                }

                return onDisk;
            });
            if (entries is null)
            {
                _incompleteKinds.Add(kind);
                continue;
            }

            var (fresh, gone) = await StoreAsync(entries.Values, existing, kind, id, true, ct);
            await log.InfoAsync($"{name}: {Titles(entries.Count, kind)} on disk", bytes: entries.Values.Sum(e => e.SizeBytes));
            await LogChangesAsync(log, name, existing.Count == 0, fresh, gone);
            if (kind == MediaKind.Series) await SyncEpisodesAsync(source, log, ct);
            // Read while the titles are still there: the service forgets their history together with them.
            await ReadAsync(source, log, "Which downloads were imported may be a bit behind.", async _ =>
            {
                await imports.SyncAsync(source, log, ct);
                return source;
            });
            added += fresh.Count;
            removed += gone.Count;
            db.ChangeTracker.Clear();
        }

        return (added, removed);
    }

    /// <summary>
    /// What isn't in the list anymore was removed there, or the list isn't complete. Radarr and Sonarr don't tell how long it
    /// has to be, so this asks about each title. One that only seems to be gone would lose its tags, which can protect it.
    /// </summary>
    private static async Task CheckMissingAsync(ConfiguredService<ILibrarySource> source, ServiceEndpoint service, IEnumerable<MediaItem> missing, CancellationToken ct)
    {
        foreach (var chunk in missing.Chunk(RequestsAtOnce))
        {
            var found = await Task.WhenAll(chunk.Select(async item => (item.Title, IsThere: await source.Integration.FindTitleAsync(service, item.Kind, item.ExternalId, ct) is not null)));
            if (found.FirstOrDefault(item => item.IsThere).Title is { } title) throw new ServiceException(ServiceProblem.BadAnswer, $"{service.Name} left {title} out of its list, although it still has it. So that list isn't complete.");
        }
    }

    /// <param name="isManager">
    /// Whether it comes from Radarr or Sonarr. Those count from 1 again after a new installation, so the same number can be
    /// another title. For a media server the number stays with the file, also when it finds out that it is something else.
    /// </param>
    private async Task<(List<LibraryEntry> Fresh, List<MediaItem> Gone)> StoreAsync(IReadOnlyCollection<LibraryEntry> entries, Dictionary<int, MediaItem> existing, MediaKind kind, int connectionId, bool isManager, CancellationToken ct)
    {
        static bool IsOther(int? one, int? other) => one is not null && other is not null && one != other;
        var fresh = new List<LibraryEntry>();
        var gone = new List<MediaItem>();
        var stored = new List<(MediaItem Item, DateTime? AddedAt)>();
        foreach (var entry in entries)
        {
            var isKnown = existing.TryGetValue(entry.ExternalId, out var item);
            if (isKnown && isManager && (kind == MediaKind.Movie ? IsOther(item!.TmdbId, entry.TmdbId) : IsOther(item!.TvdbId, entry.TvdbId)))
            {
                gone.Add(item);
                isKnown = false;
            }

            if (!isKnown)
            {
                item = new MediaItem { Kind = kind, ServiceConnectionId = connectionId, ExternalId = entry.ExternalId, Title = entry.Title, SortTitle = entry.SortTitle };
                db.AllMediaItems.Add(item);
                fresh.Add(entry);
            }

            Copy(entry, item!);
            stored.Add((item!, entry.AddedAt));
        }

        var ids = entries.Select(e => e.ExternalId).ToHashSet();
        gone.AddRange(existing.Values.Where(m => !ids.Contains(m.ExternalId)));
        db.AllMediaItems.RemoveRange(gone);
        await db.SaveChangesAsync(ct);
        foreach (var (item, addedAt) in stored) _ownAddedDates[item.Id] = addedAt;
        return (fresh, gone);
    }

    private static async Task LogChangesAsync(IActivityLog log, string name, bool isFirstSync, List<LibraryEntry> fresh, List<MediaItem> gone)
    {
        if (isFirstSync)
        {
            if (fresh.Count > 0) await log.InfoAsync($"This is the first time {name} was read, so the titles are not listed one by one");
            return;
        }

        await log.InfoAsync(fresh.Select(entry => new ActivityLine($"New: {entry.Title}", entry.Path, entry.SizeBytes)).Concat(gone.Select(item => new ActivityLine($"No longer in {name}: {item.Title}", item.Path, item.SizeBytes))));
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
        item.OtherPaths = [.. entry.OtherPaths];
        item.FileKey = entry.FileKey;
        item.Status = entry.Status;
        item.SizeBytes = entry.SizeBytes;
        item.AddedAt ??= entry.AddedAt; // See ApplyServerDetails.
        item.Monitored = entry.Monitored;
        item.Genres = [.. entry.Genres];
        item.Tags = [.. entry.Tags];
        item.Rating = entry.Rating;
        item.RuntimeMinutes = entry.RuntimeMinutes;
        item.Certification = entry.Certification;
        item.Studio = entry.Studio;
        item.PosterVersion = entry.PosterVersion;
        if (item.Kind == MediaKind.Movie)
        {
            item.Quality = entry.Quality;
            item.Resolution = entry.Resolution;
            item.VideoCodec = entry.VideoCodec;
            item.Languages = [.. entry.Languages];
            return;
        }

        item.EpisodeCount = entry.Seasons.Sum(s => s.EpisodeCount);
        item.EpisodeFileCount = entry.Seasons.Sum(s => s.EpisodeFileCount);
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

    /// <summary>Which episodes are on disk takes a request per series, so it is only asked for series that changed.</summary>
    private async Task SyncEpisodesAsync(ConfiguredService<ILibrarySource> source, IActivityLog log, CancellationToken ct)
    {
        // The start changes when a new version of this app keeps something else of the episodes.
        static string Version(MediaItem item) => "3 " + string.Join(' ', item.Seasons.Where(s => s.EpisodeFileCount > 0).OrderBy(s => s.SeasonNumber).Select(s => $"{s.SeasonNumber}:{s.EpisodeFileCount}:{s.SizeBytes}"));

        var changed = (await db.AllMediaItems.Include(m => m.Seasons).Where(m => m.ServiceConnectionId == source.Connection.Id).ToListAsync(ct)).Where(m => m.EpisodesVersion != Version(m)).ToList();
        await ReadAsync(source, log, "Which episodes are on disk may be a bit behind for some series.", async service =>
        {
            foreach (var chunk in changed.Chunk(RequestsAtOnce))
            {
                var results = await Task.WhenAll(chunk.Select(async item => (item, Episodes: await source.Integration.GetEpisodesAsync(service, item.ExternalId, ct))));
                foreach (var (item, episodes) in results)
                {
                    foreach (var season in item.Seasons) season.EpisodesOnDisk = EpisodesOf(episodes, season.SeasonNumber);
                    ApplyVideoDetails(item, episodes);
                    // One that just came in, or that has no episode yet, isn't in here. Then nobody knows how new the newest one
                    // is, and no rule may find the series because it seems old.
                    var isComplete = episodes.Sum(e => e.SizeBytes) == item.SizeBytes;
                    if (!isComplete) item.NewestEpisodeAt = null;
                    item.EpisodesVersion = isComplete ? Version(item) : null;
                }

                await db.SaveChangesAsync(ct);
            }

            return changed;
        });
    }

    private static List<int> EpisodesOf(IEnumerable<EpisodeFile> episodes, int season) => episodes.Where(e => e.SeasonNumber == season).Select(e => e.EpisodeNumber).Distinct().Order().ToList();

    /// <summary>A series can have episodes of different qualities. What most of them have is what counts.</summary>
    private static void ApplyVideoDetails(MediaItem item, IReadOnlyList<EpisodeFile> episodes)
    {
        T? Most<T>(Func<EpisodeFile, T?> select) => episodes.Select(select).Where(value => value is not null).GroupBy(value => value).OrderByDescending(group => group.Count()).Select(group => group.Key).FirstOrDefault();
        item.Quality = Most(e => e.Quality);
        item.Resolution = Most(e => e.Resolution);
        item.VideoCodec = Most(e => e.VideoCodec);
        item.NewestEpisodeAt = episodes.Max(e => e.AddedAt);
        item.Languages = episodes.SelectMany(e => e.Languages).Distinct().Order().ToList();
    }

    /// <param name="ItemOf">Which title in the library belongs to an id of a media server.</param>
    /// <param name="Titles">What the media servers call the titles.</param>
    /// <param name="Complete">The media servers that could be read.</param>
    /// <param name="Lost">Titles of a media server that Radarr or Sonarr knows as well, but without files.</param>
    private sealed record ServerResult(Dictionary<(string ServerId, string RatingKey), int> ItemOf, List<(int ItemId, string Title, int? Year)> Titles, HashSet<string> Complete, HashSet<int> Lost, int Added, int Removed);

    /// <summary>
    /// Connects what is in the media servers to the titles of Radarr and Sonarr. What those don't know, such as movies that
    /// were copied there by hand, comes into the library from the media server itself.
    /// </summary>
    private async Task<ServerResult> SyncMediaServersAsync(HashSet<MediaKind> kinds, IActivityLog log, CancellationToken ct)
    {
        var result = new ServerResult([], [], [], [], 0, 0);
        var withoutFiles = new MediaMatcher(_withoutFiles);
        var managers = (await services.GetAsync<ILibrarySource>(ct)).Select(s => s.Connection.Id).ToHashSet();
        var details = new List<(int ItemId, int ConnectionId, LibraryEntry Entry)>();
        var servers = await services.GetAsync<IMediaServer>(ct);
        foreach (var server in servers)
        {
            var (name, id) = (server.Connection.Name, server.Connection.Id);
            var matcher = new MediaMatcher(await db.AllMediaItems.AsNoTracking().Where(m => managers.Contains(m.ServiceConnectionId)).ToListAsync(ct));
            var own = await db.AllMediaItems.Include(m => m.Seasons).Where(m => m.ServiceConnectionId == id && kinds.Contains(m.Kind)).ToListAsync(ct);
            var read = await ReadAsync(server, log, "Plays stay linked to the titles they were linked to.", async service =>
            {
                var entries = await server.Integration.GetItemsAsync(service, kinds, ct);
                if (entries.Count == 0 && own.Count > 0) throw SuddenlyEmpty(name, Titles(own.Count, null));
                var unknown = new List<(MediaServerEntry Entry, IReadOnlyList<EpisodeFile> Episodes)>();
                foreach (var entry in entries)
                {
                    var known = matcher.FindAll(entry.Kind, entry.Details);
                    if (known.Count == 0 && entry.Kind == MediaKind.Series)
                    {
                        var episodes = (await server.Integration.GetEpisodesAsync(service, entry.RatingKey, ct)).Where(e => e.SizeBytes > 0).ToList();
                        known = matcher.FindByFolder(episodes) is { } sameFolder ? [sameFolder] : [];
                        if (known.Count == 0) unknown.Add((entry, episodes));
                    }
                    else if (known.Count == 0)
                    {
                        unknown.Add((entry, []));
                    }

                    if (known.Count > 0) result.ItemOf[(entry.ServerId, entry.RatingKey)] = known[0].Id;
                    details.AddRange(known.Select(item => (item.Id, id, entry.Details)));
                    result.Titles.AddRange(known.Select(item => (item.Id, entry.Details.Title, entry.Details.Year)));
                }

                return new { All = entries, Unknown = unknown };
            });
            if (read is null) continue;

            var serverId = read.All.Select(e => e.ServerId).FirstOrDefault() ?? server.Connection.ServerId ?? "";
            result.Complete.Add(serverId);
            await log.InfoAsync($"{name}: {Titles(read.All.Count, null)}");

            foreach (var kind in kinds)
            {
                var existing = own.Where(m => m.Kind == kind).ToDictionary(m => m.ExternalId);
                // Without all of Radarr and Sonarr there is no telling what they don't know.
                if (!_incompleteKinds.Contains(kind))
                {
                    var unknown = read.Unknown.Where(u => u.Entry.Kind == kind).Select(u =>
                    {
                        var lost = withoutFiles.FindAll(kind, u.Entry.Details);
                        if (lost.Count == 0 && withoutFiles.FindByFolder(u.Episodes) is { } sameFolder) lost = [sameFolder];
                        // Someone can have given it a tag there to protect it.
                        var library = (kind == MediaKind.Movie ? u.Entry.Details : WithSeasons(u.Entry.Details, u.Episodes)) with { Tags = [.. lost.SelectMany(item => item.Tags).Distinct()] };
                        return (u.Entry, u.Episodes, Library: library, IsLost: lost.Count > 0);
                    }).Where(u => u.Library.SizeBytes > 0).DistinctBy(u => u.Library.ExternalId).ToList();
                    var (fresh, gone) = await StoreAsync([.. unknown.Select(u => u.Library)], existing, kind, id, false, ct);
                    var stored = await db.AllMediaItems.Include(m => m.Seasons).Where(m => m.ServiceConnectionId == id && m.Kind == kind).ToDictionaryAsync(m => m.ExternalId, ct);
                    foreach (var (entry, episodes, library, isLost) in unknown)
                    {
                        var item = stored[library.ExternalId];
                        if (isLost) result.Lost.Add(item.Id);
                        item.Library = library.Library;
                        item.LibraryIds = library.LibraryId is { } libraryId ? [libraryId] : [];
                        item.AddedAt = library.AddedAt;
                        if (kind != MediaKind.Series) continue;
                        foreach (var season in item.Seasons) season.EpisodesOnDisk = EpisodesOf(episodes, season.SeasonNumber);
                        ApplyVideoDetails(item, episodes);
                    }

                    await db.SaveChangesAsync(ct);
                    if (unknown.Count > 0) await log.InfoAsync($"{name}: {Titles(unknown.Count, kind)} of these {(unknown.Count == 1 ? "is" : "are")} not in {(kind == MediaKind.Movie ? "Radarr" : "Sonarr")}", bytes: unknown.Sum(u => u.Library.SizeBytes));
                    var stillThere = read.All.Where(e => e.Kind == kind).Select(e => e.Details.ExternalId).ToHashSet();
                    await LogChangesAsync(log, name, existing.Count == 0, fresh, gone.Where(m => !stillThere.Contains(m.ExternalId)).ToList());
                    result = result with { Added = result.Added + fresh.Count, Removed = result.Removed + gone.Count(m => !stillThere.Contains(m.ExternalId)) };
                }

                foreach (var item in await db.AllMediaItems.AsNoTracking().Where(m => m.ServiceConnectionId == id && m.Kind == kind).Select(m => new { m.Id, m.ExternalId }).ToListAsync(ct))
                    result.ItemOf.TryAdd((serverId, item.ExternalId.ToString(CultureInfo.InvariantCulture)), item.Id);
            }

            db.ChangeTracker.Clear();
        }

        if (servers.All(server => !_problems.ContainsKey(server.Connection.Id))) await ApplyServerDetailsAsync(managers, details, ct);
        return result;
    }

    /// <summary>The media server knows best since when something is there: the date of Radarr changes with every upgrade.</summary>
    private async Task ApplyServerDetailsAsync(HashSet<int> managers, List<(int ItemId, int ConnectionId, LibraryEntry Entry)> details, CancellationToken ct)
    {
        var leftOut = await ServerLibraries.GetLeftOutAsync(db, ct);
        var detailsOf = details.ToLookup(d => d.ItemId, d => d.Entry);
        var keysOf = details.ToLookup(d => d.ItemId, d => string.Create(CultureInfo.InvariantCulture, $"{d.ConnectionId}:{d.Entry.ExternalId}"));
        foreach (var item in await db.AllMediaItems.Where(m => managers.Contains(m.ServiceConnectionId)).ToListAsync(ct))
        {
            if (!_ownAddedDates.TryGetValue(item.Id, out var ownDate)) continue; // Not read this time.
            item.AddedAt = detailsOf[item.Id].Min(e => e.AddedAt) ?? ownDate;
            item.LibraryIds = detailsOf[item.Id].Select(e => e.LibraryId).OfType<string>().Distinct().ToList();
            item.Library = detailsOf[item.Id].OrderBy(e => e.LibraryId is not null && leftOut.Contains(e.LibraryId)).Select(e => e.Library).FirstOrDefault();
            item.ServerKeys = keysOf[item.Id].Distinct().ToList();
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>What someone excluded has to stay excluded, also when it gets another name later on.</summary>
    private async Task UpdateExcludedAsync(CancellationToken ct)
    {
        var kept = await db.KeptTitles.Where(k => k.TmdbId == null || k.TvdbId == null).ToListAsync(ct);
        if (kept.Count == 0) return;
        var excluded = new ExcludedTitles(kept);
        foreach (var item in await db.AllMediaItems.AsNoTracking().Where(m => m.TmdbId != null || m.TvdbId != null).ToListAsync(ct))
            foreach (var found in excluded.Find(item)) ExcludedTitles.Learn(found, item);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private static LibraryEntry WithSeasons(LibraryEntry entry, IReadOnlyList<EpisodeFile> episodes) => entry with
    {
        SizeBytes = FileSizes(episodes),
        Path = FoldersOf(episodes).FirstOrDefault(),
        OtherPaths = FoldersOf(episodes).Skip(1).ToList(),
        Seasons = episodes.GroupBy(e => e.SeasonNumber).Select(season => new LibrarySeason(season.Key, FileSizes(season), season.Select(e => e.EpisodeNumber).Distinct().Count(), season.Select(e => e.EpisodeNumber).Distinct().Count())).ToList()
    };

    /// <summary>Most of the time one, but the seasons can also be in different places.</summary>
    private static IEnumerable<string> FoldersOf(IReadOnlyList<EpisodeFile> episodes) => episodes.SelectMany(e => e.OtherPaths.Prepend(e.Path)).OfType<string>().Select(SeriesFolder).Where(folder => folder.Length > 0).Distinct();

    /// <summary>A file with two episodes is listed twice, each time with its full size.</summary>
    private static long FileSizes(IEnumerable<EpisodeFile> episodes) => episodes.DistinctBy(e => e.Path).Sum(e => e.SizeBytes);

    /// <summary>The folder of the file, or the one above it when that is a folder of one season.</summary>
    private static string SeriesFolder(string file)
    {
        var folder = file[..Math.Max(0, file.LastIndexOfAny(['/', '\\']))];
        var name = MediaNames.LastFolder(folder) ?? "";
        return name.StartsWith("season", StringComparison.Ordinal) || name.StartsWith("specials", StringComparison.Ordinal) ? folder[..Math.Max(0, folder.LastIndexOfAny(['/', '\\']))] : folder;
    }

    private async Task<int> SyncPlaysAsync(HashSet<MediaKind> kinds, IActivityLog log, CancellationToken ct)
    {
        var total = 0;
        foreach (var source in await services.GetAsync<IWatchHistorySource>(ct))
        {
            var (name, id) = (source.Connection.Name, source.Connection.Id);
            // Everything is compared every time, because plays can also be corrected, imported or removed afterwards.
            var stored = (await db.MediaPlays.AsNoTracking().Where(p => p.ServiceConnectionId == id && kinds.Contains(p.Kind)).ToListAsync(ct)).ToDictionary(p => p.ExternalId);
            var history = await ReadAsync(source, log, "The watch history from the last sync stays.", async service =>
            {
                var found = await source.Integration.GetPlaysAsync(service, kinds, ct);
                var foundById = found.Plays.ToDictionary(p => p.ExternalId);
                var lost = stored.Values.Count(p => !foundById.TryGetValue(p.ExternalId, out var same) || same.WatchedAt != p.WatchedAt);
                if (stored.Count >= ManyPlays && lost > stored.Count / 4)
                    throw new ServiceException(ServiceProblem.BadAnswer, $"{Number(lost)} of the {Count(stored.Count, "play")} we know are suddenly gone from {name}. If you started over there, disconnect it here and connect it again.");
                return found;
            });
            if (history is null) continue;

            if (history.ServerId is not null) await db.ServiceConnections.Where(c => c.Id == id).ExecuteUpdateAsync(set => set.SetProperty(c => c.ServerId, history.ServerId), ct);
            int fresh = 0, changed = 0;
            foreach (var entry in history.Plays)
            {
                if (!stored.Remove(entry.ExternalId, out var play))
                {
                    play = new MediaPlay { ServiceConnectionId = id, ExternalId = entry.ExternalId, Title = entry.Title, UserName = entry.UserName, Person = entry.UserName };
                    Copy(entry, play);
                    db.MediaPlays.Add(play);
                    fresh++;
                }
                else if (ToEntry(play) != entry)
                {
                    db.MediaPlays.Attach(play);
                    Copy(entry, play);
                    changed++;
                }
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            foreach (var gone in stored.Values.Select(p => p.Id).Chunk(500)) await db.MediaPlays.Where(p => gone.Contains(p.Id)).ExecuteDeleteAsync(ct);

            await log.InfoAsync($"{name}: {Count(history.Plays.Count, "play")}, {Number(fresh)} new{(changed > 0 ? $", {Number(changed)} changed" : "")}{(stored.Count > 0 ? $", {Number(stored.Count)} removed there" : "")}");
            total += fresh;
        }

        return total;
    }

    private static PlayEntry ToEntry(MediaPlay play) => new(play.ExternalId, play.Kind, play.Title, play.WatchedAt)
    {
        RatingKey = play.RatingKey,
        Year = play.Year,
        SeasonNumber = play.SeasonNumber,
        EpisodeNumber = play.EpisodeNumber,
        EpisodeTitle = play.EpisodeTitle,
        StartedAt = play.StartedAt,
        GroupId = play.GroupId,
        UserName = play.UserName,
        AccountId = play.AccountId,
        AccountName = play.AccountName,
        DurationSeconds = play.DurationSeconds,
        PercentComplete = play.PercentComplete,
        Completed = play.Completed,
        IsMarked = play.IsMarked
    };

    private static void Copy(PlayEntry entry, MediaPlay play)
    {
        play.Kind = entry.Kind;
        play.RatingKey = entry.RatingKey;
        play.Title = entry.Title;
        play.Year = entry.Year;
        play.SeasonNumber = entry.SeasonNumber;
        play.EpisodeNumber = entry.EpisodeNumber;
        play.EpisodeTitle = entry.EpisodeTitle;
        play.StartedAt = entry.StartedAt;
        play.GroupId = entry.GroupId;
        play.UserName = entry.UserName;
        play.AccountId = entry.AccountId;
        play.AccountName = entry.AccountName;
        play.WatchedAt = entry.WatchedAt;
        play.DurationSeconds = entry.DurationSeconds;
        play.PercentComplete = entry.PercentComplete;
        play.Completed = entry.Completed;
        play.IsMarked = entry.IsMarked;
    }

    /// <returns>The titles with a name that someone watched something of, without it being clear which one that was.</returns>
    private async Task<HashSet<int>> MatchPlaysAsync(HashSet<MediaKind> kinds, ServerResult servers, IActivityLog log, CancellationToken ct)
    {
        var loose = new HashSet<int>();
        var matcher = new MediaMatcher(await db.AllMediaItems.AsNoTracking().Include(m => m.Seasons).Where(m => kinds.Contains(m.Kind)).ToListAsync(ct), servers.Titles);
        var serverOf = await GetServersAsync(ct);
        var groups = (await db.MediaPlays.Where(p => kinds.Contains(p.Kind)).Select(p => new { p.Id, p.ServiceConnectionId, p.Kind, p.RatingKey, p.Title, p.Year, p.MediaItemId, p.SeasonNumber }).ToListAsync(ct))
            .GroupBy(p => new { p.ServiceConnectionId, p.Kind, p.RatingKey, p.Title, p.Year, p.MediaItemId });
        var unmatched = 0;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var group in groups)
        {
            var key = group.Key;
            var server = serverOf.GetValueOrDefault(key.ServiceConnectionId);
            int? match;
            if (key.RatingKey is not null && server is not null && servers.ItemOf.TryGetValue((server, key.RatingKey), out var item)) match = item;
            // Without the media server only the title is left to go by, so an earlier match is the better one.
            else if (key.MediaItemId is not null && (server is null || !servers.Complete.Contains(server))) match = key.MediaItemId;
            // The title also finds plays from before the media server gave the item a new id.
            else match = matcher.FindByTitle(key.Kind, key.Title, key.Year, group.Max(p => p.SeasonNumber))?.Id;

            if (match is null)
            {
                unmatched += group.Count();
                loose.UnionWith(matcher.FindNamesakes(key.Kind, key.Title, key.Year).Select(item => item.Id));
            }

            if (match == key.MediaItemId) continue;
            foreach (var ids in group.Select(p => p.Id).Chunk(500)) await db.MediaPlays.Where(p => ids.Contains(p.Id)).ExecuteUpdateAsync(set => set.SetProperty(p => p.MediaItemId, match), ct);
        }

        await transaction.CommitAsync(ct);
        if (unmatched > 0) await log.InfoAsync($"{Count(unmatched, "play")} of titles that are no longer in your library, or that have the same name as another one");
        return loose;
    }

    /// <summary>Remembers for which titles it isn't certain what is known, so that no rule removes them by itself.</summary>
    private async Task MarkDoubtsAsync(HashSet<MediaKind> kinds, HashSet<int> lost, HashSet<int> loose, CancellationToken ct)
    {
        var managers = (await services.GetAsync<ILibrarySource>(ct)).Select(s => s.Connection.Id).ToHashSet();
        var hasServer = (await services.GetAsync<IMediaServer>(ct)).Count > 0;
        foreach (var item in await db.AllMediaItems.Where(m => kinds.Contains(m.Kind)).ToListAsync(ct))
        {
            var isManaged = managers.Contains(item.ServiceConnectionId);
            // What wasn't read this time stays the way it was.
            if (!isManaged && (_problems.ContainsKey(item.ServiceConnectionId) || _incompleteKinds.Contains(item.Kind))) continue;
            item.Doubt = lost.Contains(item.Id) ? Doubt.LostByManager : isManaged && hasServer && item.ServerKeys.Count == 0 ? Doubt.NotInServer : loose.Contains(item.Id) ? Doubt.LoosePlays : null;
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// A media server keeps its own list of what was watched, next to the more detailed one of a service that watches it.
    /// Both are read, because the media server also knows what happened before the other service was there, but every play
    /// has to count once.
    /// </summary>
    private async Task MarkDuplicatesAsync(HashSet<int> detailedSources, IActivityLog log, CancellationToken ct)
    {
        var margin = TimeSpan.FromMinutes(15);
        var serverOf = await GetServersAsync(ct);
        var plays = await db.MediaPlays.AsNoTracking().Select(p => new { p.Id, p.ServiceConnectionId, p.Person, p.Kind, p.MediaItemId, p.Title, p.SeasonNumber, p.EpisodeNumber, p.StartedAt, p.WatchedAt, HasAccount = p.AccountId != null, p.IsDuplicate }).ToListAsync(ct);
        var changes = new List<(long Id, bool IsDuplicate)>();
        foreach (var server in plays.GroupBy(p => serverOf.GetValueOrDefault(p.ServiceConnectionId) ?? $"service {p.ServiceConnectionId}"))
        {
            var known = new Dictionary<object, List<(string Person, bool HasAccount, DateTime From, DateTime To)>>();
            foreach (var source in server.GroupBy(p => p.ServiceConnectionId).OrderByDescending(s => detailedSources.Contains(s.Key)).ThenBy(s => s.Key))
            {
                var own = new List<(object Key, string Person, bool HasAccount, DateTime From, DateTime To)>();
                foreach (var play in source)
                {
                    var key = (play.Kind, play.MediaItemId?.ToString(CultureInfo.InvariantCulture) ?? MediaMatcher.Normalize(play.Title), play.SeasonNumber, play.EpisodeNumber);
                    // Someone the media server lets in without logging in is "Local" in one service, and the owner in the other.
                    var isDuplicate = known.TryGetValue(key, out var others)
                        && others.Any(o => (o.Person == play.Person || (!o.HasAccount && !play.HasAccount)) && play.WatchedAt >= o.From - margin && play.WatchedAt <= o.To + margin);
                    if (isDuplicate != play.IsDuplicate) changes.Add((play.Id, isDuplicate));
                    if (!isDuplicate) own.Add((key, play.Person, play.HasAccount, play.StartedAt ?? play.WatchedAt, play.WatchedAt));
                }

                foreach (var (key, person, hasAccount, from, to) in own)
                {
                    if (!known.TryGetValue(key, out var times)) known[key] = times = [];
                    times.Add((person, hasAccount, from, to));
                }
            }
        }

        foreach (var group in changes.GroupBy(c => c.IsDuplicate))
            foreach (var ids in group.Select(c => c.Id).Chunk(500)) await db.MediaPlays.Where(p => ids.Contains(p.Id)).ExecuteUpdateAsync(set => set.SetProperty(p => p.IsDuplicate, group.Key), ct);

        var duplicates = await db.MediaPlays.CountAsync(p => p.IsDuplicate, ct);
        if (duplicates > 0) await log.InfoAsync($"{Count(duplicates, "play")} known from two services, counted once");
    }

    /// <summary>The media server behind every service. A service that doesn't say so must be about the only one there is.</summary>
    private async Task<Dictionary<int, string>> GetServersAsync(CancellationToken ct)
    {
        var servers = (await services.GetAsync<IMediaServer>(ct)).Select(s => s.Connection.ServerId).OfType<string>().Distinct().ToList();
        return (await db.ServiceConnections.AsNoTracking().ToListAsync(ct)).Select(c => (c.Id, Server: c.ServerId ?? (servers.Count == 1 ? servers[0] : null))).Where(c => c.Server is not null).ToDictionary(c => c.Id, c => c.Server!);
    }

    private async Task SyncRequestsAsync(HashSet<MediaKind> kinds, IActivityLog log, CancellationToken ct)
    {
        var sources = await services.GetAsync<IRequestSource>(ct);
        if (sources.Count == 0) return;

        var matcher = new MediaMatcher(await db.AllMediaItems.AsNoTracking().Where(m => kinds.Contains(m.Kind)).ToListAsync(ct));
        foreach (var source in sources)
        {
            var (name, id) = (source.Connection.Name, source.Connection.Id);
            var stored = db.MediaRequests.Where(r => r.ServiceConnectionId == id && db.AllMediaItems.Any(m => m.Id == r.MediaItemId && kinds.Contains(m.Kind)));
            var before = await stored.CountAsync(ct);
            var requests = await ReadAsync(source, log, "The requests from the last sync stay.", async service =>
                await source.Integration.GetRequestsAsync(service, kinds, ct) is { } found && (found.Count > 0 || before == 0) ? found : throw SuddenlyEmpty(name, Count(before, "request")));
            if (requests is null) continue;

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await stored.ExecuteDeleteAsync(ct);
            db.MediaRequests.AddRange(requests.OrderBy(r => r.RequestedAt).SelectMany(r => matcher.FindAll(r.Kind, r.TmdbId, r.TvdbId, null).Select(item => new MediaRequest
            {
                ServiceConnectionId = id,
                ExternalId = r.ExternalId,
                ExternalMediaId = r.ExternalMediaId,
                MediaItemId = item.Id,
                UserName = r.UserName,
                AccountId = r.AccountId,
                AccountName = r.AccountName,
                Person = r.UserName,
                RequestedAt = r.RequestedAt,
                Seasons = [.. r.Seasons]
            })));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
            await log.InfoAsync($"{name}: {Count(requests.Count, "request")}");
        }
    }

    private async Task FinishAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var connection in (await db.ServiceConnections.ToListAsync(ct)).Where(c => services.FindIntegration(c.Type) is ILibrarySource or IMediaServer or IWatchHistorySource or IRequestSource))
        {
            connection.SyncProblem = _problems.GetValueOrDefault(connection.Id);
            if (connection.SyncProblem is null) connection.SyncedAt = now;
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        if (_problems.Count == 0) await db.SetSettingAsync(SyncedAtSetting, Now());
    }

    /// <summary>Reads from a service. Returns null when that fails, after logging what is wrong and what that means.</summary>
    private async Task<TResult?> ReadAsync<TSource, TResult>(ConfiguredService<TSource> source, IActivityLog log, string consequence, Func<ServiceEndpoint, Task<TResult>> read) where TSource : IServiceIntegration where TResult : class
    {
        var connection = source.Connection;
        try
        {
            if (connection.CheckSucceeded == false) throw new ServiceException(ServiceProblem.Unreachable, connection.CheckMessage ?? $"{connection.Name} doesn't work.");
            return await read(services.ToEndpoint(connection));
        }
        catch (ServiceException ex)
        {
            db.ChangeTracker.Clear();
            var isKnown = _problems.TryGetValue(connection.Id, out var known) && known == ex.Message;
            _problems[connection.Id] = ex.Message;
            await log.ErrorAsync(isKnown ? $"{connection.Name}: {consequence}" : $"{ex.Message} {consequence}");
            return null;
        }
    }

    private static ServiceException SuddenlyEmpty(string name, string before) =>
        new(ServiceProblem.BadAnswer, $"{name} says that it has nothing at all, while there were {before} last time. That is probably a mistake. If it really is empty now, disconnect it here and connect it again.");

    private string Now() => time.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static string Titles(int count, MediaKind? kind) => kind switch { MediaKind.Movie => Count(count, "movie"), MediaKind.Series => Count(count, "series", "series"), _ => Count(count, "title") };

    private static string Count(int count, string one, string? many = null) => $"{Number(count)} {(count == 1 ? one : many ?? one + "s")}";

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    internal static string Size(long bytes) => bytes >= 1L << 40
        ? (bytes / (double)(1L << 40)).ToString("0.0", CultureInfo.InvariantCulture) + " TB"
        : (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
}
