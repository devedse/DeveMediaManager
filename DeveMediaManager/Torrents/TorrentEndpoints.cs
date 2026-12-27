using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Torrents;

public static class TorrentEndpoints
{
    public record FileDto(string Path, long SizeBytes, string? UsedAt);
    /// <param name="Seen">Has to come back with what someone does with it, so nothing happens to what they didn't see.</param>
    public record TorrentDto(int ClientId, string Hash, string Seen, string Name, string? Tracker, string? Category, long SizeBytes, TorrentUse Use, long UnusedBytes, long FreesBytes, bool CanGo, DateTime? CanGoAt, string Explanation, bool SharesFiles, bool MayBeOnlyCopy,
        DateTime? AddedAt, DateTime? FinishedAt, bool IsStopped, long SeedingSeconds, double? Ratio, int? ItemId, int FileCount);
    public record RuleDto(string Tracker, RemovalMode Mode, double MinimumDays, double? MinimumRatio, string? PausedBecause);

    /// <param name="Confirmed">With Auto: the torrents in the list that someone agreed to.</param>
    public record RuleUpdate(string Tracker, RemovalMode Mode, double MinimumDays, double? MinimumRatio, IReadOnlyList<string>? Confirmed);

    /// <param name="HasMedia">Whether the media folder is connected.</param>
    /// <param name="IsCurrent">False when something changed since the last check, so the list can be different now.</param>
    /// <param name="Problem">Why the last check couldn't find out everything. Null when it could.</param>
    public record TorrentsDto(bool HasMedia, bool IsCurrent, string? Problem, DateTime? CheckedAt, IReadOnlyList<TorrentDto> Torrents, IReadOnlyList<RuleDto> Rules);
    public record ChosenTorrent(int ClientId, string Hash, string Seen);

    public static void MapTorrentEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/torrents");
        group.MapGet("", async (AppDbContext db, MediaDisk disk, ListState lists, CancellationToken ct) =>
        {
            var torrents = await db.Torrents.AsNoTracking().OrderByDescending(t => t.SizeBytes).ToListAsync(ct);
            return new TorrentsDto(disk.IsThere, await lists.IsCurrentAsync(FeatureCatalog.Torrents, ct), await lists.GetProblemAsync(FeatureCatalog.Torrents, ct), torrents.Count == 0 ? null : torrents.Max(t => t.CheckedAt), torrents.Select(t => new TorrentDto(t.ServiceConnectionId, t.Hash, TorrentJudge.SeenOf(t), t.Name, t.Tracker, t.Category, t.SizeBytes, t.Use, t.UnusedBytes, t.FreesBytes, t.CanGo, t.CanGoAt,
                t.Explanation, t.SharesFiles, t.MayBeOnlyCopy, t.AddedAt, t.FinishedAt, t.IsStopped, t.SeedingSeconds, t.Ratio, t.MediaItemId, t.Files.Count)).ToList(),
                (await db.TrackerRules.AsNoTracking().OrderBy(r => r.Tracker).ToListAsync(ct)).Select(r => new RuleDto(r.Tracker, r.Mode, r.MinimumDays, r.MinimumRatio, r.Auto.PausedBecause)).ToList());
        });
        group.MapGet("/{clientId:int}/{hash}/files", async (int clientId, string hash, AppDbContext db, CancellationToken ct) =>
            await db.Torrents.AsNoTracking().FirstOrDefaultAsync(t => t.ServiceConnectionId == clientId && t.Hash == hash, ct) is { } torrent ? Results.Ok(torrent.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(f => new FileDto(f.Path, f.SizeBytes, f.UsedAt))) : Results.NotFound());

        group.MapPost("/check", async (JobQueue jobs, MediaDisk disk, ClaimsPrincipal user, CancellationToken ct) =>
        {
            disk.Forget(); // Someone who asks for it may have just changed something on the disk.
            await jobs.AddAsync([JobQueue.Create(JobKind.CheckTorrents, new { }, "Check torrents", "Started manually", user.UserName(), "check-torrents")], ct);
            return Results.Accepted();
        });

        group.MapPut("/rules", SaveRuleAsync);
        group.MapDelete("/rules/{tracker}", async (string tracker, AppDbContext db, JobQueue jobs, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (await db.TrackerRules.FirstOrDefaultAsync(r => r.Tracker == tracker, ct) is not { } rule) return Results.NotFound();
            db.TrackerRules.Remove(rule);
            await db.SaveChangesAsync(ct);
            await jobs.CancelAsync(TorrentCheck.GroupOf(tracker), ct);
            await activities.RecordAsync(new(ActivityKind.Settings, $"Remove the rule for {tracker}", "Changed on the Torrents page", user.UserName()), "Its torrents are no longer removed automatically.");
            await jobs.AddAsync([JobQueue.Create(JobKind.CheckTorrents, new { }, "Check torrents", $"The rule for {tracker} was removed", user.UserName(), "check-torrents")], ct);
            return Results.NoContent();
        });

        group.MapPost("/remove", async (IReadOnlyList<ChosenTorrent> chosen, AppDbContext db, JobQueue jobs, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var hashes = chosen.Select(c => c.Hash).ToList();
            var found = (await db.Torrents.AsNoTracking().Where(t => hashes.Contains(t.Hash)).ToListAsync(ct)).Where(t => chosen.Any(c => c.ClientId == t.ServiceConnectionId && c.Hash == t.Hash)).ToList();
            if (found.Count == 0 || found.Count != chosen.Count) return Results.Problem("Some of these torrents no longer exist. Review the updated list and try again.", statusCode: StatusCodes.Status400BadRequest);
            if (found.FirstOrDefault(t => !chosen.Contains(new ChosenTorrent(t.ServiceConnectionId, t.Hash, TorrentJudge.SeenOf(t)))) is { } changed) return Results.Problem($"{changed.Name} has changed since the list was loaded. Review the updated list and try again.", statusCode: StatusCodes.Status400BadRequest);
            if (found.FirstOrDefault(t => t.Files.Any(f => f.UsedAt == f.Path)) is { } direct) return Results.Problem($"{direct.Name} can't be removed: your library uses its files directly from the torrent's folder (not hardlinked), so they would be deleted from your library too.", statusCode: StatusCodes.Status400BadRequest);
            var together = $"by-hand:{Guid.NewGuid():N}";
            var added = await jobs.AddAsync(found.Select(t => TorrentCheck.CreateJob(t, false, user.UserName(), together)).ToList(), ct);
            return Results.Ok(new { Added = added });
        });
    }

    private static async Task<IResult> SaveRuleAsync(RuleUpdate update, AppDbContext db, JobQueue jobs, TorrentCheck check, ListState lists, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct)
    {
        IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);
        if (string.IsNullOrWhiteSpace(update.Tracker) || update.Tracker.Length > 253) return Problem("Choose a tracker.");
        if (update.MinimumDays is < 0 or > 3650 || double.IsNaN(update.MinimumDays)) return Problem("The seeding time must be between 0 and 3,650 days.");
        if (update.MinimumRatio is <= 0 or > 1000) return Problem("The ratio must be between 0 and 1,000.");

        var rule = await db.TrackerRules.FirstOrDefaultAsync(r => r.Tracker == update.Tracker, ct);
        var isNew = rule is null;
        rule ??= db.TrackerRules.Add(new TrackerRule { Tracker = update.Tracker }).Entity;
        var isChanged = isNew || rule.MinimumDays != update.MinimumDays || rule.MinimumRatio != update.MinimumRatio;
        // The list to agree to only follows from the new rule after a check, so that comes first.
        if (update.Mode == RemovalMode.Auto && isChanged) return Problem("Save the rule and review what it would remove before you turn on Auto.");
        if (update.Mode == RemovalMode.Auto && (rule.Mode != RemovalMode.Auto || rule.Auto.PausedBecause is not null))
        {
            if (update.Confirmed is not { } confirmed) return Problem("Review the list before you turn on Auto.");
            if (!await lists.IsCurrentAsync(FeatureCatalog.Torrents, ct)) return Problem("Settings or services have changed since the last check. Check again and review the updated list.");
            var ready = await db.Torrents.AsNoTracking().Where(t => t.Tracker == rule.Tracker && t.CanGo).ToListAsync(ct);
            if (ready.Count(t => !confirmed.Contains(TorrentJudge.SeenOf(t))) is > 0 and var unseen) return Problem($"The list has changed: {Text.Count(unseen, "torrent is", "torrents are")} new or different. Review the updated list and try again.");
            rule.Auto.Confirm(ready.Count);
        }

        var wasAuto = rule.Mode == RemovalMode.Auto;
        (rule.Mode, rule.MinimumDays, rule.MinimumRatio) = (update.Mode, update.MinimumDays, update.MinimumRatio);
        if (rule.Mode == RemovalMode.Manual) rule.Auto = new AutoState();
        await db.SaveChangesAsync(ct);
        await jobs.CancelAsync(TorrentCheck.GroupOf(rule.Tracker), ct);
        await activities.RecordAsync(new(ActivityKind.Settings, $"{(isNew ? "Add" : "Change")} the rule for {rule.Tracker}", "Changed on the Torrents page", user.UserName()),
            $"Torrents that are no longer needed can be removed {(rule.MinimumDays <= 0 ? "right away" : $"after {Text.Days(rule.MinimumDays)} of seeding{(rule.MinimumRatio is { } ratio ? $" or at a ratio of {ratio:0.##}" : "")}")}. {(rule.Mode == RemovalMode.Auto ? "They are removed automatically." : "They are only removed manually.")}");
        if (isChanged) await jobs.AddAsync([JobQueue.Create(JobKind.CheckTorrents, new { }, "Check torrents", $"The rule for {rule.Tracker} changed", user.UserName(), "check-torrents")], ct);
        else if (rule.Mode == RemovalMode.Auto && !wasAuto) await check.RunRulesAsync(null, ct);
        return Results.NoContent();
    }
}
