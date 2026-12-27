using System.Security.Claims;
using System.Text.Json;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Library;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Removal;

public static class RemovalEndpoints
{
    public record RuleDto(int Id, string Name, JsonElement Filters, RemovalMode Mode, string? PausedBecause, DateTime? LastRunAt, string? LastResult);

    /// <param name="Confirmed">With Auto: what was in the list that someone agreed to.</param>
    public record RuleUpdate(string Name, JsonElement Filters, RemovalMode Mode, IReadOnlyList<string>? Confirmed);
    public record PreviewRequest(JsonElement Filters, int? RuleId);

    /// <param name="Mistake">Why these filters can't be automatic.</param>
    /// <param name="Problem">Why it would do nothing right now.</param>
    public record PreviewDto(IReadOnlyList<int> Ids, long SizeBytes, IReadOnlyList<int> UncertainIds, int Kept, string? Mistake, string? Problem);
    public record KeepRequest(IReadOnlyList<int> ItemIds, int RuleId);

    /// <param name="ItemIds">Which titles of the library it is about. There can be more than one copy, or none right now.</param>
    public record KeptDto(int Id, int RuleId, string Title, string KeptBy, DateTime KeptAt, IReadOnlyList<int> ItemIds);

    /// <param name="Seasons">Null or empty for the whole title.</param>
    /// <param name="Seen">What was known about it when someone chose it, as the library gave it.</param>
    public record RemoveItem(int Id, int[]? Seasons, string? Seen);
    public record RemoveRequest(IReadOnlyList<RemoveItem> Items);

    public static void MapRemovalEndpoints(this RouteGroupBuilder api)
    {
        var rules = api.MapGroup("/title-rules");
        rules.MapGet("/{kind}", async (MediaKind kind, AppDbContext db, CancellationToken ct) => (await db.TitleRules.AsNoTracking().Where(r => r.Kind == kind).OrderBy(r => r.Id).ToListAsync(ct)).Select(ToDto));
        rules.MapPost("/{kind}/preview", PreviewAsync);
        rules.MapPost("/{kind}", (MediaKind kind, RuleUpdate update, AppDbContext db, JobQueue jobs, TitleRules titleRules, ListState lists, SyncWorker sync, IActivityRunner activities, ClaimsPrincipal user, TimeProvider time, CancellationToken ct) =>
            SaveAsync(new TitleRule { Kind = kind, Name = "", FiltersJson = "", CreatedAt = time.GetUtcNow().UtcDateTime }, update, db, jobs, titleRules, lists, sync, activities, user, ct));
        rules.MapPut("/{id:int}", async (int id, RuleUpdate update, AppDbContext db, JobQueue jobs, TitleRules titleRules, ListState lists, SyncWorker sync, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct) =>
            await db.TitleRules.FirstOrDefaultAsync(r => r.Id == id, ct) is { } rule ? await SaveAsync(rule, update, db, jobs, titleRules, lists, sync, activities, user, ct) : Results.NotFound());
        rules.MapDelete("/{id:int}", async (int id, AppDbContext db, JobQueue jobs, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (await db.TitleRules.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } rule) return Results.NotFound();
            db.TitleRules.Remove(rule);
            await db.SaveChangesAsync(ct);
            await db.KeptTitles.Where(k => k.RuleId == id).ExecuteDeleteAsync(ct);
            await jobs.CancelAsync(TitleRules.GroupOf(id), ct);
            await activities.RecordAsync(new(ActivityKind.Settings, $"Remove the rule \"{rule.Name}\"", PageOf(rule.Kind), user.UserName()), "Only the rule is gone. Nothing happened to the titles.");
            return Results.NoContent();
        });

        api.MapGet("/kept/{kind}", async (MediaKind kind, AppDbContext db, CancellationToken ct) =>
        {
            var all = await db.KeptTitles.AsNoTracking().Where(k => k.Kind == kind).OrderBy(k => k.Title).ToListAsync(ct);
            var excluded = new ExcludedTitles(all);
            var items = (await db.MediaItems.AsNoTracking().Where(m => m.Kind == kind).ToListAsync(ct)).SelectMany(item => excluded.Find(item).Select(kept => (kept.Id, ItemId: item.Id))).ToLookup(found => found.Id, found => found.ItemId);
            return all.Select(k => new KeptDto(k.Id, k.RuleId, k.Title, k.KeptBy, k.KeptAt, items[k.Id].ToList()));
        });
        api.MapPost("/kept", KeepAsync);
        api.MapDelete("/kept/{id:int}", async (int id, AppDbContext db, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (await db.KeptTitles.FirstOrDefaultAsync(k => k.Id == id, ct) is not { } kept) return Results.NotFound();
            db.KeptTitles.Remove(kept);
            await db.SaveChangesAsync(ct);
            await activities.RecordAsync(new(ActivityKind.Settings, $"No longer exclude {kept.Title}", PageOf(kept.Kind), user.UserName()), "Rules can find it again.");
            return Results.NoContent();
        });

        api.MapPost("/library/remove", RemoveAsync);
    }

    private static string PageOf(MediaKind kind) => $"Changed on the {(kind == MediaKind.Movie ? "Movies" : "Series")} page";

    private static RuleDto ToDto(TitleRule rule) => new(rule.Id, rule.Name, JsonSerializer.Deserialize<JsonElement>(rule.FiltersJson), rule.Mode, rule.Auto.PausedBecause, rule.Auto.LastRunAt, rule.Auto.LastResult);

    private static IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);

    private const string NotCurrent = "A service or this page was changed after the last sync, so this list can be different soon. Sync first, and then look at it again.";

    private static async Task<IResult> PreviewAsync(MediaKind kind, PreviewRequest request, ListState lists, TitleRules rules, CancellationToken ct)
    {
        try
        {
            var filter = TitleFilter.Parse(request.Filters, kind);
            var match = await rules.FindAsync(kind, filter, request.RuleId, ct);
            return Results.Ok(new PreviewDto(match.Items.Select(i => i.Id).ToList(), match.Items.Sum(i => i.SizeBytes), match.Uncertain.Select(i => i.Id).ToList(), match.Kept,
                TitleRules.FindMistake(filter) ?? filter.FindMissingExclusion(match.All) ?? (await lists.IsCurrentAsync(FeatureCatalog.For(kind), ct) ? null : NotCurrent), await rules.FindProblemAsync(kind, filter, ct)));
        }
        catch (FormatException ex)
        {
            return Problem(ex.Message);
        }
    }

    private static async Task<IResult> SaveAsync(TitleRule rule, RuleUpdate update, AppDbContext db, JobQueue jobs, TitleRules rules, ListState lists, SyncWorker sync, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = update.Name?.Trim() ?? "";
        if (name.Length is 0 or > 60) return Problem("Give the rule a name of at most 60 characters.");
        if (await db.TitleRules.AnyAsync(r => r.Kind == rule.Kind && r.Id != rule.Id && r.Name.ToLower() == name.ToLower(), ct)) return Problem("There is another rule with this name.");
        TitleFilter filter;
        try
        {
            filter = TitleFilter.Parse(update.Filters, rule.Kind);
        }
        catch (FormatException ex)
        {
            return Problem(ex.Message);
        }

        var filters = JsonSerializer.Serialize(update.Filters);
        var isNew = rule.Id == 0;
        var (before, hasChanged) = (rule.Mode, rule.FiltersJson != filters);
        if (update.Mode == RemovalMode.Auto)
        {
            if (TitleRules.FindMistake(filter) is { } mistake) return Problem(mistake);
            // Someone has to have seen what it removes, and again after every change of what it finds. A paused rule that only
            // gets another name stays paused.
            if (before != RemovalMode.Auto || hasChanged || (rule.Auto.PausedBecause is not null && update.Confirmed is not null))
            {
                if (update.Confirmed is not { } confirmed) return Problem("Look at what it would remove before you make it automatic.");
                if (!await lists.IsCurrentAsync(FeatureCatalog.For(rule.Kind), ct)) return Problem(NotCurrent);
                var match = await rules.FindAsync(rule.Kind, filter, rule.Id, ct);
                if (match.Items.Select(item => item.Seen).Except(confirmed).Count() is > 0 and var unseen) return Problem($"The list changed since you looked at it: {Text.Count(unseen, "title")} in it {(unseen == 1 ? "is" : "are")} new or different. Look at it again.");
                rule.Auto.Confirm(match.Items.Count);
            }
        }

        (rule.Name, rule.FiltersJson, rule.Mode) = (name, filters, update.Mode);
        if (rule.Mode == RemovalMode.Manual) rule.Auto = new AutoState();
        if (isNew) db.TitleRules.Add(rule);
        await db.SaveChangesAsync(ct);
        if (!isNew) await jobs.CancelAsync(TitleRules.GroupOf(rule.Id), ct);

        var isAuto = rule.Mode == RemovalMode.Auto;
        if (isNew || hasChanged || before != rule.Mode)
        {
            await activities.RecordAsync(new(ActivityKind.Settings, $"{(isNew ? "Add" : "Change")} the rule \"{rule.Name}\"", PageOf(rule.Kind), user.UserName()),
                isAuto ? $"It removes by itself what it finds, after every sync. It started with a list of {Text.Count(rule.Auto.Confirmed, "title")}." : "It removes nothing by itself.");
        }

        if (isAuto && (before != RemovalMode.Auto || hasChanged || isNew))
        {
            // Someone may have watched something since the last sync, so it looks at that first.
            if (await rules.IsUpToDateAsync(ct)) await rules.RunAsync(ct);
            else sync.Request($"The rule \"{rule.Name}\" is on Auto now", user.UserName());
        }

        return Results.Ok(ToDto(rule));
    }

    private static async Task<IResult> KeepAsync(KeepRequest request, AppDbContext db, IActivityRunner activities, ClaimsPrincipal user, TimeProvider time, CancellationToken ct)
    {
        var rule = request.RuleId == KeptTitle.EveryRule ? null : await db.TitleRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == request.RuleId, ct);
        if (rule is null && request.RuleId != KeptTitle.EveryRule) return Results.NotFound();
        var items = await db.MediaItems.AsNoTracking().Where(m => request.ItemIds.Contains(m.Id) && (rule == null || m.Kind == rule.Kind)).ToListAsync(ct);
        var known = new ExcludedTitles(await db.KeptTitles.AsNoTracking().Where(k => k.RuleId == request.RuleId).ToListAsync(ct));
        // Two copies of the same movie are excluded together.
        var fresh = items.Where(item => known.Find(item).Count == 0).DistinctBy(item => (item.Kind, TitleKey.For(item))).ToList();
        db.KeptTitles.AddRange(fresh.Select(item => ExcludedTitles.Create(item, request.RuleId, user.UserName(), time.GetUtcNow().UtcDateTime)));
        await db.SaveChangesAsync(ct);

        foreach (var kind in fresh.GroupBy(item => item.Kind))
        {
            var titles = kind.Select(item => item.Title).ToList();
            await activities.RecordAsync(new(ActivityKind.Settings, titles.Count == 1 ? $"Exclude {titles[0]}" : $"Exclude {Text.Count(titles.Count, "title")}", PageOf(kind.Key), user.UserName()),
                $"{(titles.Count == 1 ? "" : $"{string.Join(", ", titles.Take(10))}{(titles.Count > 10 ? " and more" : "")}. ")}{(rule is null ? "No rule finds it, and nobody can remove it by accident." : $"The rule \"{rule.Name}\" leaves it alone.")}");
        }

        return Results.NoContent();
    }

    private static async Task<IResult> RemoveAsync(RemoveRequest request, AppDbContext db, LibraryQuery library, TitleRules rules, JobQueue jobs, ClaimsPrincipal user, CancellationToken ct)
    {
        if (request.Items.Count == 0 || request.Items.Select(i => i.Id).Distinct().Count() != request.Items.Count) return Problem("Choose what to remove.");
        var ids = request.Items.Select(i => i.Id).ToList();
        var kinds = await db.MediaItems.Where(m => ids.Contains(m.Id)).Select(m => m.Kind).Distinct().ToListAsync(ct);
        if (kinds.Count > 1) return Problem("Choose either movies or series.");
        var items = kinds.Count == 0 ? [] : (await library.GetAsync(kinds[0], null, ct)).Items.Where(i => ids.Contains(i.Id)).ToDictionary(i => i.Id);
        if (items.Count != ids.Count) return Problem("Some of these titles are gone already. Look at the list again.");
        if (items.Values.FirstOrDefault(i => i.KeptFrom.Contains(KeptTitle.EveryRule)) is { } kept) return Problem($"{kept.Title} is excluded. Take it off that list first.");
        if (request.Items.FirstOrDefault(i => items[i.Id].Seen != i.Seen) is { } changed) return Problem($"What is known about {items[changed.Id].Title} changed since you looked at it. Look at the list again.");

        var group = $"by-hand:{Guid.NewGuid():N}";
        var added = await jobs.AddAsync(request.Items.Select(chosen =>
        {
            var item = items[chosen.Id];
            // All seasons that are on disk is still not the whole series: that would also stop it from getting new ones.
            var seasons = chosen.Seasons is { Length: > 0 } ? chosen.Seasons.Distinct().Order().ToArray() : null;
            return TitleRules.CreateJob(kinds[0], item, seasons, null, $"Chosen by hand: {rules.Describe(item)}", user.UserName(), group);
        }).ToList(), ct);
        return Results.Ok(new { Added = added });
    }
}
