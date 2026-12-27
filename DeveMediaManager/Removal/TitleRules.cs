using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Library;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Removal;

/// <summary>Works out which titles a rule finds, and lets the automatic ones do their work after every sync.</summary>
public sealed class TitleRules(AppDbContext db, LibraryQuery library, ServiceStore services, FolderSettings folders, MediaDisk disk, JobQueue jobs, IActivityRunner activities, TimeProvider time)
{
    /// <summary>With an older sync, someone could have watched something in the meantime.</summary>
    private static readonly TimeSpan OldestSync = TimeSpan.FromHours(3);

    /// <summary>What is known is as good as new right after a sync.</summary>
    private static readonly TimeSpan JustSynced = TimeSpan.FromMinutes(5);

    /// <param name="Uncertain">Titles of which nobody knows whether they were watched, see <see cref="TitleFilter.IsUncertain"/>.</param>
    /// <param name="Kept">How many it finds that have to stay.</param>
    /// <param name="Total">All titles, whether it finds them or not.</param>
    public sealed record Match(IReadOnlyList<LibraryItemDto> Items, IReadOnlyList<LibraryItemDto> Uncertain, int Kept, int Total, IReadOnlyList<LibraryItemDto> All);

    public static string GroupOf(int ruleId) => $"title-rule:{ruleId}";

    /// <param name="ruleId">Null for a rule that isn't saved yet.</param>
    public async Task<Match> FindAsync(MediaKind kind, TitleFilter filter, int? ruleId, CancellationToken ct)
    {
        var zone = time.LocalTimeZone;
        var found = await library.GetAsync(kind, zone.Id, ct);
        var now = TimeZoneInfo.ConvertTimeFromUtc(time.GetUtcNow().UtcDateTime, zone);
        var matches = found.Items.Where(item => filter.Matches(item, now, zone)).ToLookup(item => item.KeptFrom.Any(rule => rule == KeptTitle.EveryRule || rule == ruleId));
        var uncertain = matches[false].Where(item => filter.IsUncertain(item, found.HistoryStartsAt, time.GetUtcNow().UtcDateTime)).ToHashSet();
        return new Match(matches[false].Where(item => !uncertain.Contains(item)).OrderByDescending(item => item.SizeBytes).ToList(), uncertain.ToList(), matches[true].Count(), found.Items.Count, found.Items);
    }

    /// <summary>Why these filters are not safe to use without anyone looking. Null when they are.</summary>
    public static string? FindMistake(TitleFilter filter) =>
        filter.IsEmpty ? "Without a filter this would remove everything."
        : filter.AgeDays is null or < 1 ? $"Set the filter \"{filter.AgeName}\" to at least a few days ago. Otherwise it could remove something that came in today and that nobody had time to watch."
        : null;

    /// <summary>Why nothing may be removed automatically right now, because something isn't known. Null when all is well.</summary>
    public async Task<string?> FindProblemAsync(MediaKind kind, TitleFilter filter, CancellationToken ct)
    {
        if (!await db.IsEnabledAsync(FeatureCatalog.For(kind), ct)) return $"The {FeatureCatalog.For(kind).Name} page is turned off.";
        var now = time.GetUtcNow().UtcDateTime;
        var connections = await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);
        bool Has<T>() => connections.Any(c => services.FindIntegration(c.Type) is T);
        foreach (var connection in connections)
        {
            var integration = services.FindIntegration(connection.Type);
            if (integration is not (IMediaServer or IWatchHistorySource or IRequestSource) && (integration as ILibrarySource)?.Kind != kind) continue;
            if (connection.SyncProblem is not null) return $"{connection.Name} could not be read: {connection.SyncProblem}";
            if (connection.SyncedAt is not { } synced || now - synced > OldestSync) return $"{connection.Name} was not read in the last {OldestSync.TotalHours:0} hours.";
        }

        // Without the media server, what people watched can only be found by its name. It often has another name there, for
        // example in another language, and then it would look as if nobody watched it.
        if (filter.UsesPlays && (!Has<IWatchHistorySource>() || !Has<IMediaServer>())) return "Without Plex it isn't certain who watched what. Connect it first.";
        // What someone only marked as watched tells nothing about the rest.
        if (filter.UsesPlays && !await db.MediaPlays.AnyAsync(play => !play.IsMarked, ct)) return "There is no watch history at all, so everything looks as if nobody watched it.";
        if (filter.UsesRequests && !Has<IRequestSource>()) return "No connected service knows who asked for what. Connect Seerr.";
        // Radarr can see the disk while this app can't, for example when the app started before the disk was there.
        if (await folders.IsMissingAsync(disk, ct)) return "The folder with your media isn't there right now, or it is empty, so this app can't see what else would go. See Settings, Folders.";
        return null;
    }

    /// <summary>Whether the last sync was just now, so there is nothing new to find out.</summary>
    public async Task<bool> IsUpToDateAsync(CancellationToken ct) => await SyncWorker.GetDateAsync(db, LibrarySync.SyncedAtSetting, ct) is { } synced && time.GetUtcNow().UtcDateTime - synced < JustSynced;

    /// <summary>Lets every automatic rule look for titles, and makes a job for each one it finds.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var claimed = new HashSet<int>();
        foreach (var rule in await db.TitleRules.Where(r => r.Mode == RemovalMode.Auto && r.Auto.PausedBecause == null).OrderBy(r => r.Id).ToListAsync(ct))
        {
            rule.Auto.LastResult = await RunAsync(rule, claimed, ct);
            rule.Auto.LastRunAt = time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<string> RunAsync(TitleRule rule, HashSet<int> claimed, CancellationToken ct)
    {
        if (Read(rule) is not { } filter) return await PauseAsync(rule, "Its filters were made by another version of this app, and can't be read anymore. Choose them again.");
        if (FindMistake(filter) is { } mistake) return await PauseAsync(rule, mistake);
        if (await FindProblemAsync(rule.Kind, filter, ct) is { } problem) return $"Did nothing. {problem}";

        var match = await FindAsync(rule.Kind, filter, rule.Id, ct);
        if (filter.FindMissingExclusion(match.All) is { } missing) return await PauseAsync(rule, missing);
        var most = rule.Auto.MostAtOnce(match.Total);
        if (match.Items.Count > most) return await PauseAsync(rule, $"It suddenly finds {Text.Count(match.Items.Count, "title")}, while no more than {Text.Number(most)} at once is normal. Look at the list, and turn it on again if it is right.");

        var titles = match.Items.Where(item => claimed.Add(item.Id)).ToList();
        // What went in another way, by hand or by another rule, is no longer something that this one may do.
        rule.Auto.Lower(titles.Count);
        if (titles.Count == 0) return "Found nothing to remove.";
        var refused = await jobs.AddAutomaticAsync(titles.Select(item => CreateJob(rule.Kind, item, null, rule.Id, $"The rule \"{rule.Name}\" found it: {Describe(item)}", ActivityStart.Schedule, GroupOf(rule.Id))).ToList(), ct);
        return $"Found {Text.Count(titles.Count, "title")} to remove, {Text.Size(titles.Sum(item => item.SizeBytes))}.{(refused > 0 ? $" {Text.Number(refused)} of them couldn't go before, see Activity. It tries those again after a day." : "")}";
    }

    /// <summary>Returns null when it was made by another version, that had other filters.</summary>
    internal static TitleFilter? Read(TitleRule rule)
    {
        try
        {
            return TitleFilter.Parse(rule.FiltersJson, rule.Kind);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<string> PauseAsync(TitleRule rule, string reason)
    {
        rule.Auto.PausedBecause = reason;
        await activities.RecordAsync(new(ActivityKind.Titles, $"Pause the rule \"{rule.Name}\"", reason, ActivityStart.Schedule), "Nothing was removed. It stays paused until someone looks at it.", ActivityStatus.Warning);
        return "Paused, and removed nothing.";
    }

    public static Job CreateJob(MediaKind kind, LibraryItemDto item, int[]? seasons, int? ruleId, string reason, string triggeredBy, string groupKey) =>
        JobQueue.Create(JobKind.RemoveTitle, new TitleRemover.Payload(item.Id, item.Seen, kind, item.Title, seasons, ruleId), seasons is null ? $"Remove {item.Title}" : $"Remove {Text.Seasons(seasons)} of {item.Title}", reason, triggeredBy, groupKey);

    /// <summary>What is known about a title, for the activity: that is what you want to know when it is gone.</summary>
    public string Describe(LibraryItemDto item)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var watched = item.LastWatchedAt is { } last ? $"last watched {Ago(now - last)} by {item.Watchers[0].User}" : "nobody watched it";
        var added = item.AddedAt is { } at ? $", added {Ago(now - at)}" : "";
        if (item.NewestEpisodeAt is { } newest && item.AddedAt is { } first && (newest - first).TotalDays >= 1) added += $", newest episode {Ago(now - newest)}";
        var requested = item.Requests.Count > 0 ? $", requested by {string.Join(", ", item.Requests.Select(r => r.User).Distinct())}" : "";
        return $"{watched}{added}{requested}.";
    }

    private static string Ago(TimeSpan time) => time.TotalDays switch
    {
        < 1 => "today",
        < 60 => $"{Text.Count((long)time.TotalDays, "day")} ago",
        < 730 => $"{(long)(time.TotalDays / 30.44)} months ago",
        _ => $"{(long)(time.TotalDays / 365.25)} years ago"
    };
}
