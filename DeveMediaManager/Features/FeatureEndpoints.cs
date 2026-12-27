using System.Security.Claims;
using System.Text.Json;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Duplicates;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Features;

/// <summary>A part of the app with its own page, which can be switched on or off on that page.</summary>
/// <param name="CountsPlays">Whether the page has a setting for what counts as watched.</param>
/// <param name="HasMode">Whether the page as a whole is Manual or Auto. Other pages have that per rule, or remove nothing.</param>
/// <param name="Options">The type of its other settings.</param>
public record FeatureDefinition(string Key, string Name, bool EnabledByDefault, bool CountsPlays = false, bool HasMode = false, Type? Options = null);

public static class FeatureCatalog
{
    public static readonly FeatureDefinition Movies = new("movies", "Movies", true, CountsPlays: true);
    public static readonly FeatureDefinition Series = new("series", "Series", true, CountsPlays: true);
    public static readonly FeatureDefinition Downloads = new("downloads", "Downloads", true);
    public static readonly FeatureDefinition Torrents = new("torrents", "Torrents", true, Options: typeof(TorrentOptions));
    public static readonly FeatureDefinition Leftovers = new("leftovers", "Leftovers", true, HasMode: true, Options: typeof(LeftoverOptions));
    public static readonly FeatureDefinition Duplicates = new("duplicates", "Duplicates", true, HasMode: true, Options: typeof(DuplicateOptions));

    public static readonly IReadOnlyList<FeatureDefinition> All = [Movies, Series, Downloads, Torrents, Leftovers, Duplicates];

    public static FeatureDefinition For(MediaKind kind) => kind == MediaKind.Movie ? Movies : Series;
}

public static class FeatureEndpoints
{
    /// <param name="MinimumPercent">Someone who stopped before this point does not count as having watched it.</param>
    public record FeatureDto(string Key, string Name, bool Enabled, int? MinimumPercent, RemovalMode? Mode, object? Options, string? PausedBecause);

    /// <summary>What is null stays as it is.</summary>
    /// <param name="Confirmed">With Auto: what was in the list that someone agreed to.</param>
    public record FeatureUpdate(bool Enabled, int? MinimumPercent = null, RemovalMode? Mode = null, JsonElement? Options = null, IReadOnlyList<string>? Confirmed = null);

    public static async Task<bool> IsEnabledAsync(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) => (await db.GetSettingAsync(feature, ct)).Enabled;

    public static async Task<int> GetMinimumPercentAsync(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) => (await db.GetSettingAsync(feature, ct)).MinimumPercent;

    public static void MapFeatureEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/features", async (AppDbContext db, CancellationToken ct) =>
        {
            var stored = await db.FeatureSettings.AsNoTracking().ToDictionaryAsync(f => f.Key, ct);
            return FeatureCatalog.All.Select(f =>
            {
                var setting = stored.GetValueOrDefault(f.Key) ?? new FeatureSetting { Key = f.Key, Enabled = f.EnabledByDefault };
                return new FeatureDto(f.Key, f.Name, setting.Enabled, f.CountsPlays ? setting.MinimumPercent : null, f.HasMode ? setting.Mode : null, f.Options is null ? null : FeatureOptionsReader.Read(f.Options, setting.OptionsJson), setting.Auto.PausedBecause);
            });
        });

        api.MapPut("/features/{key}", SaveAsync);
    }

    private static async Task<IResult> SaveAsync(string key, FeatureUpdate update, AppDbContext db, ClaimsPrincipal user, IActivityRunner activities, SyncWorker sync, JobQueue jobs, LeftoverCheck leftovers, DuplicateFinder duplicates, ListState lists, AutoPauser pauser, CancellationToken ct)
    {
        IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);
        if (FeatureCatalog.All.FirstOrDefault(f => f.Key == key) is not { } feature) return Results.NotFound();
        if (update.MinimumPercent is < 0 or > 90) return Problem("The percentage must be between 0% and 90%.");
        FeatureOptions? options = null;
        if (feature.Options is not null && update.Options is { } json)
        {
            try
            {
                options = FeatureOptionsReader.Read(feature.Options, json.GetRawText());
            }
            catch (JsonException)
            {
                return Problem("These settings are invalid.");
            }

            if (options.FindMistake() is { } mistake) return Problem(mistake);
        }

        var setting = await db.FeatureSettings.FindAsync([key], ct);
        if (setting is null) db.FeatureSettings.Add(setting = new FeatureSetting { Key = key, Enabled = feature.EnabledByDefault });
        var (wasEnabled, oldPercent, oldMode, oldOptions) = (setting.Enabled, setting.MinimumPercent, setting.Mode, feature.Options is null ? null : FeatureOptionsReader.Read(feature.Options, setting.OptionsJson));
        var hasNewOptions = options is not null && JsonSerializer.Serialize(options, options.GetType()) != JsonSerializer.Serialize(oldOptions, options.GetType());
        var mode = feature.HasMode ? update.Mode ?? oldMode : RemovalMode.Manual;
        if (mode == RemovalMode.Auto && feature.HasMode && (oldMode != RemovalMode.Auto || setting.Auto.PausedBecause is not null || hasNewOptions))
        {
            // Other settings can find other things, and that has to be seen first.
            if (hasNewOptions) return Problem("Save the other settings and review the list before you turn on Auto.");
            if (update.Confirmed is not { } confirmed) return Problem("Review the list before you turn on Auto.");
            if (!await lists.IsCurrentAsync(feature, ct)) return Problem("Settings or services have changed since the last check. Check again and review the updated list.");
            var ready = feature == FeatureCatalog.Leftovers ? (await db.Leftovers.AsNoTracking().Where(leftover => leftover.CanGo).ToListAsync(ct)).Select(LeftoverCheck.SeenOf).ToList()
                : (await db.DuplicateSets.AsNoTracking().Where(set => set.State == DuplicateState.Found).ToListAsync(ct)).Select(DuplicateFinder.SeenOf).ToList();
            if (ready.Except(confirmed).Count() is > 0 and var unseen) return Problem($"The list has changed: {Text.Count(unseen, "item is", "items are")} new or different. Review the updated list and try again.");
            setting.Auto.Confirm(ready.Count);
        }

        (setting.Enabled, setting.Mode) = (update.Enabled, mode);
        if (mode == RemovalMode.Manual) setting.Auto = new AutoState();
        if (feature.CountsPlays) setting.MinimumPercent = update.MinimumPercent ?? oldPercent;
        if (hasNewOptions) setting.OptionsJson = JsonSerializer.Serialize(options, options!.GetType(), FeatureOptionsReader.Json);
        // Rules can find other things now, and that has to be seen first.
        if (setting.MinimumPercent != oldPercent) await pauser.PauseForPlaysAsync(feature == FeatureCatalog.Movies ? MediaKind.Movie : MediaKind.Series, user.UserName(), ct);
        if (options is TorrentOptions torrents && torrents.PartlyUsedGigabytes < ((TorrentOptions)oldOptions!).PartlyUsedGigabytes) await pauser.PauseForPartlyUsedAsync(user.UserName(), ct);
        await db.SaveChangesAsync(ct);
        if (mode == RemovalMode.Manual || !setting.Enabled) await CancelAsync(feature, setting.Enabled, db, jobs, ct);
        // Nothing looks for changes while it is off, so by the time it is turned on again the list says nothing anymore.
        if (!setting.Enabled) await lists.SetAsync(feature, null);

        var reason = $"Changed on the {feature.Name} page";
        Task RecordAsync(string title, string summary) => activities.RecordAsync(new(ActivityKind.Settings, title, reason, user.UserName()), summary);
        if (wasEnabled != update.Enabled)
        {
            var state = update.Enabled ? "on" : "off";
            await RecordAsync($"Turn {state} {feature.Name}", $"{feature.Name} is now {state}");
            if (update.Enabled && feature != FeatureCatalog.Downloads && feature != FeatureCatalog.Duplicates) sync.Request($"{feature.Name} was turned on", user.UserName());
        }

        if (oldPercent != setting.MinimumPercent)
            await RecordAsync($"Change what counts as watched for {feature.Name}", setting.MinimumPercent == 0 ? "Every play counts as watched" : $"Counts as watched from {setting.MinimumPercent}% (was {oldPercent}%)");
        if (oldMode != mode) await RecordAsync($"Turn {(mode == RemovalMode.Auto ? "on" : "off")} Auto for {feature.Name}", $"{feature.Name} are {(mode == RemovalMode.Auto ? "now" : "no longer")} {(feature == FeatureCatalog.Duplicates ? "hardlinked" : "removed")} automatically");
        if (hasNewOptions)
        {
            await RecordAsync($"Change the settings of {feature.Name}", Describe(options!));
            if (feature == FeatureCatalog.Leftovers) await jobs.AddAsync([JobQueue.Create(JobKind.CheckLeftovers, new { }, "Look for leftovers", "The settings were changed", user.UserName(), "check-leftovers")], ct);
            if (feature == FeatureCatalog.Torrents) await jobs.AddAsync([JobQueue.Create(JobKind.CheckTorrents, new { }, "Check torrents", "The settings were changed", user.UserName(), "check-torrents")], ct);
        }

        if (mode == RemovalMode.Auto && oldMode != RemovalMode.Auto) await (feature == FeatureCatalog.Leftovers ? leftovers.RunAutoAsync(null, ct) : duplicates.RunAutoAsync(ct));
        return Results.NoContent();
    }

    /// <summary>Forgets what still waits to be removed by itself. Turning off the page also stops the rules on it.</summary>
    private static async Task CancelAsync(FeatureDefinition feature, bool isOn, AppDbContext db, JobQueue jobs, CancellationToken ct)
    {
        List<string> groups = feature == FeatureCatalog.Leftovers ? [LeftoverCheck.Group] : feature == FeatureCatalog.Duplicates ? [DuplicateFinder.Group]
            : isOn ? []
            : feature == FeatureCatalog.Torrents ? (await db.TrackerRules.Select(rule => rule.Tracker).ToListAsync(ct)).Select(TorrentCheck.GroupOf).ToList()
            : feature == FeatureCatalog.Downloads ? []
            : (await db.TitleRules.Where(rule => rule.Kind == (feature == FeatureCatalog.Movies ? MediaKind.Movie : MediaKind.Series)).Select(rule => rule.Id).ToListAsync(ct)).Select(TitleRules.GroupOf).ToList();
        foreach (var group in groups) await jobs.CancelAsync(group, ct);
    }

    private static string Describe(FeatureOptions options) => options switch
    {
        TorrentOptions torrents => $"Partly used torrents can be removed when that frees up at least {torrents.PartlyUsedGigabytes:0.##} GB",
        LeftoverOptions leftovers => $"Can be removed after {Text.Days(leftovers.MinimumDays)} without changes: {(leftovers.Reasons.Count == 0 ? "nothing" : string.Join(", ", leftovers.Reasons.Select(LeftoverCheck.Describe)))}",
        DuplicateOptions duplicates => $"Looks for files of at least {Text.Number(duplicates.MinimumMegabytes)} MB every {(duplicates.EveryDays == 1 ? "day" : Text.Days(duplicates.EveryDays))} at {duplicates.Hour:00}:00",
        _ => "Saved"
    };
}
