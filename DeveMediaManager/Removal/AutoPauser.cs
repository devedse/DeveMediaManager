using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Features;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Services;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Removal;

public enum ServiceChange
{
    Connected,

    /// <summary>It has another address, so it can be another one.</summary>
    Moved,
    Disconnected
}

/// <summary>
/// Stops what goes by itself when someone changes something that decides what a rule finds. Then nobody saw what it would
/// remove now. Without a service, for example, a movie can look as if nobody watched it, or a torrent as if nothing uses it.
/// </summary>
public sealed class AutoPauser(AppDbContext db, ServiceStore services, JobQueue jobs, IActivityRunner activities)
{
    private const string Titles = "this rule may match different titles";

    public Task PauseForAsync(ServiceConnection connection, ServiceChange change, string user, CancellationToken ct = default)
    {
        var integration = services.FindIntegration(connection.Type);
        var cause = change switch
        {
            ServiceChange.Connected => $"{connection.Name} was connected",
            ServiceChange.Moved => $"The address of {connection.Name} was changed",
            _ => $"{connection.Name} was disconnected"
        };
        return PauseAsync(cause, user, rule =>
        {
            var filter = TitleRules.Read(rule);
            return integration is IMediaServer || (integration as ILibrarySource)?.Kind == rule.Kind ? Titles
                : integration is IWatchHistorySource && filter?.UsesPlays != false ? Titles
                : integration is IRequestSource && filter?.UsesRequests != false ? Titles : null;
        }, integration is ILibrarySource or IMediaServer or ITorrentSource, integration is ILibrarySource or IMediaServer or IDownloadSource, ct);
    }

    /// <summary>Makes the rules that are about a service follow its new name, and not find the titles of another one that gets the old name.</summary>
    public async Task FollowNameAsync(string from, string to, string user, CancellationToken ct = default)
    {
        // A rule can still be about a service that was disconnected. Now that there is one with that name again, it would be about this one.
        await PauseAsync($"A new service with the name {to} was added", user, rule => TitleRules.Read(rule) is { } filter && filter.IsAbout(to) && !filter.IsAbout(from) ? Titles : null, false, false, ct);
        foreach (var rule in (await db.TitleRules.ToListAsync(ct)).Where(rule => TitleRules.Read(rule)?.IsAbout(from) == true)) rule.FiltersJson = TitleFilter.Rename(rule.FiltersJson, from, to);
        await db.SaveChangesAsync(ct);
    }

    public Task PauseForPlaysAsync(MediaKind kind, string user, CancellationToken ct) =>
        PauseAsync("The setting for what counts as watched was changed", user, rule => rule.Kind == kind && TitleRules.Read(rule)?.UsesPlays != false ? Titles : null, false, false, ct);

    public Task PauseForPartlyUsedAsync(string user, CancellationToken ct) => PauseAsync("The setting for partly used torrents was changed", user, _ => null, true, false, ct);

    public Task PauseForLibrariesAsync(ServiceConnection connection, string user, CancellationToken ct) =>
        PauseAsync($"The included libraries of {connection.Name} were changed", user, _ => Titles, true, true, ct);

    public Task PauseForFoldersAsync(ServiceConnection connection, string user, CancellationToken ct) =>
        PauseAsync($"The folder mappings of {connection.Name} were changed", user, _ => null, true, true, ct);

    /// <param name="about">What it changes for a rule of the Movies or Series page. Null when it changes nothing for that one.</param>
    private async Task PauseAsync(string cause, string user, Func<TitleRule, string?> about, bool withTorrents, bool withLeftovers, CancellationToken ct)
    {
        var paused = new List<string>();
        var groups = new List<string>();
        void Pause(AutoState auto, string what, string group, string subject)
        {
            paused.Add(what);
            groups.Add(group);
            auto.PausedBecause = $"{cause}, so {subject}. Review the list before turning Auto back on.";
        }

        foreach (var rule in await db.TitleRules.Where(r => r.Mode == RemovalMode.Auto && r.Auto.PausedBecause == null).OrderBy(r => r.Id).ToListAsync(ct))
            if (about(rule) is { } subject) Pause(rule.Auto, $"the rule \"{rule.Name}\"", TitleRules.GroupOf(rule.Id), subject);
        if (withTorrents)
        {
            foreach (var rule in await db.TrackerRules.Where(r => r.Mode == RemovalMode.Auto && r.Auto.PausedBecause == null).OrderBy(r => r.Tracker).ToListAsync(ct))
                Pause(rule.Auto, $"the rule for {rule.Tracker}", TorrentCheck.GroupOf(rule.Tracker), "different torrents may be removed");
        }

        if (withLeftovers && await db.FeatureSettings.FirstOrDefaultAsync(f => f.Key == FeatureCatalog.Leftovers.Key && f.Mode == RemovalMode.Auto && f.Auto.PausedBecause == null, ct) is { } leftovers)
            Pause(leftovers.Auto, "Leftovers", LeftoverCheck.Group, "different leftovers may be removed");

        if (paused.Count == 0) return;
        await db.SaveChangesAsync(ct);
        foreach (var group in groups) await jobs.CancelAsync(group, ct);
        await activities.RecordAsync(new(ActivityKind.Settings, "Pause automatic removal", $"{cause}, so different items may be removed", user),
            $"Paused until you review the list: {string.Join(", ", paused)}.", ActivityStatus.Warning);
    }
}
