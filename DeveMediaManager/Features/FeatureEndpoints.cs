using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Features;

/// <summary>A part of the app with its own page, which can be switched on or off on that page.</summary>
/// <param name="CountsPlays">Whether the page has a setting for what counts as watched.</param>
public record FeatureDefinition(string Key, string Name, bool EnabledByDefault, bool CountsPlays);

public static class FeatureCatalog
{
    public static readonly FeatureDefinition Movies = new("movies", "Movies", true, CountsPlays: true);
    public static readonly FeatureDefinition Series = new("series", "Series", true, CountsPlays: true);
    public static readonly FeatureDefinition Downloads = new("downloads", "Downloads", true, CountsPlays: false);

    public static readonly IReadOnlyList<FeatureDefinition> All = [Movies, Series, Downloads];

    public static FeatureDefinition For(MediaKind kind) => kind == MediaKind.Movie ? Movies : Series;
}

public static class FeatureEndpoints
{
    /// <param name="MinimumPercent">Someone who stopped before this point does not count as having watched it.</param>
    public record FeatureDto(string Key, string Name, bool Enabled, int? MinimumPercent);
    public record FeatureUpdate(bool Enabled, int? MinimumPercent);

    public static async Task<bool> IsEnabledAsync(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) =>
        (await db.FeatureSettings.AsNoTracking().FirstOrDefaultAsync(f => f.Key == feature.Key, ct))?.Enabled ?? feature.EnabledByDefault;

    public static async Task<int> GetMinimumPercentAsync(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) =>
        (await db.FeatureSettings.AsNoTracking().FirstOrDefaultAsync(f => f.Key == feature.Key, ct))?.MinimumPercent ?? FeatureSetting.DefaultMinimumPercent;

    public static void MapFeatureEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/features", async (AppDbContext db, CancellationToken ct) =>
        {
            var stored = await db.FeatureSettings.AsNoTracking().ToDictionaryAsync(f => f.Key, ct);
            return FeatureCatalog.All.Select(f => new FeatureDto(f.Key, f.Name, stored.GetValueOrDefault(f.Key)?.Enabled ?? f.EnabledByDefault,
                f.CountsPlays ? stored.GetValueOrDefault(f.Key)?.MinimumPercent ?? FeatureSetting.DefaultMinimumPercent : null));
        });

        api.MapPut("/features/{key}", async (string key, FeatureUpdate update, AppDbContext db, ClaimsPrincipal user, IActivityRunner activities, SyncWorker sync) =>
        {
            var feature = FeatureCatalog.All.FirstOrDefault(f => f.Key == key);
            if (feature is null) return Results.NotFound();
            if (update.MinimumPercent is < 0 or > 90) return Results.Problem("Choose something between 0% and 90%.", statusCode: StatusCodes.Status400BadRequest);

            var setting = await db.FeatureSettings.FindAsync(key);
            if (setting is null) db.FeatureSettings.Add(setting = new FeatureSetting { Key = key, Enabled = feature.EnabledByDefault });
            var (wasEnabled, oldPercent) = (setting.Enabled, setting.MinimumPercent);
            setting.Enabled = update.Enabled;
            if (feature.CountsPlays) setting.MinimumPercent = update.MinimumPercent ?? oldPercent;
            await db.SaveChangesAsync();

            var reason = $"Changed on the {feature.Name} page";
            if (wasEnabled != update.Enabled)
            {
                var state = update.Enabled ? "on" : "off";
                await activities.RecordAsync(new(ActivityKind.Settings, $"Turn {state} {feature.Name}", reason, user.UserName()), $"{feature.Name} is now {state}");
                if (update.Enabled && feature.CountsPlays) sync.Request($"{feature.Name} was turned on", user.UserName());
            }

            if (oldPercent != setting.MinimumPercent)
            {
                await activities.RecordAsync(new(ActivityKind.Settings, $"Change what counts as watched for {feature.Name}", reason, user.UserName()),
                    setting.MinimumPercent == 0 ? "Everything someone started counts" : $"Someone has to get to at least {setting.MinimumPercent}%, it was {oldPercent}%");
            }

            return Results.NoContent();
        });
    }
}
