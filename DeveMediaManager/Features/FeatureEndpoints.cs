using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Features;

/// <summary>A part of the app with its own page, which can be switched on or off on that page.</summary>
public record FeatureDefinition(string Key, string Name, bool EnabledByDefault);

public static class FeatureCatalog
{
    public static readonly FeatureDefinition Movies = new("movies", "Movies", true);
    public static readonly FeatureDefinition Series = new("series", "Series", true);

    public static readonly IReadOnlyList<FeatureDefinition> All = [Movies, Series];
}

public static class FeatureEndpoints
{
    public record FeatureDto(string Key, string Name, bool Enabled);
    public record FeatureUpdate(bool Enabled);

    public static async Task<bool> IsEnabledAsync(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) =>
        (await db.FeatureSettings.AsNoTracking().FirstOrDefaultAsync(f => f.Key == feature.Key, ct))?.Enabled ?? feature.EnabledByDefault;

    public static void MapFeatureEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/features", async (AppDbContext db, CancellationToken ct) =>
        {
            var stored = await db.FeatureSettings.AsNoTracking().ToDictionaryAsync(f => f.Key, f => f.Enabled, ct);
            return FeatureCatalog.All.Select(f => new FeatureDto(f.Key, f.Name, stored.GetValueOrDefault(f.Key, f.EnabledByDefault)));
        });

        api.MapPut("/features/{key}", async (string key, FeatureUpdate update, AppDbContext db, ClaimsPrincipal user, IActivityRunner activities, SyncWorker sync) =>
        {
            var feature = FeatureCatalog.All.FirstOrDefault(f => f.Key == key);
            if (feature is null) return Results.NotFound();
            if (await db.IsEnabledAsync(feature, CancellationToken.None) == update.Enabled) return Results.NoContent();

            var setting = await db.FeatureSettings.FindAsync(key);
            if (setting is null) db.FeatureSettings.Add(new FeatureSetting { Key = key, Enabled = update.Enabled });
            else setting.Enabled = update.Enabled;
            await db.SaveChangesAsync();

            var state = update.Enabled ? "on" : "off";
            await activities.RecordAsync(new(ActivityKind.Settings, $"Turn {state} {feature.Name}", $"Changed on the {feature.Name} page", user.UserName()), $"{feature.Name} is now {state}");
            if (update.Enabled) sync.Request($"{feature.Name} was turned on", user.UserName());
            return Results.NoContent();
        });
    }
}
