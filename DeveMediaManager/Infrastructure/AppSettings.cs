using System.Globalization;
using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Infrastructure;

/// <summary>Settings for the app as a whole. Settings of a feature are on the page of that feature.</summary>
public record AppSettings(int SyncIntervalHours, int KeepActivityDays)
{
    public static readonly AppSettings Default = new(6, 365);

    public static async Task<AppSettings> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var stored = await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        int Read(string key, int fallback) => int.TryParse(stored.GetValueOrDefault(key), CultureInfo.InvariantCulture, out var value) ? value : fallback;
        return new AppSettings(Read(nameof(SyncIntervalHours), Default.SyncIntervalHours), Read(nameof(KeepActivityDays), Default.KeepActivityDays));
    }
}

public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/settings", (AppDbContext db, CancellationToken ct) => AppSettings.LoadAsync(db, ct));

        api.MapPut("/settings", async (AppSettings settings, AppDbContext db, ClaimsPrincipal user, IActivityRunner activities) =>
        {
            if (settings.SyncIntervalHours is < 1 or > 168) return Results.Problem("The sync interval must be between 1 hour and 1 week.", statusCode: StatusCodes.Status400BadRequest);
            if (settings.KeepActivityDays is < 7 or > 3650) return Results.Problem("Activity must be kept for at least 7 days and at most 10 years.", statusCode: StatusCodes.Status400BadRequest);

            await db.SetSettingAsync(nameof(AppSettings.SyncIntervalHours), settings.SyncIntervalHours.ToString(CultureInfo.InvariantCulture));
            await db.SetSettingAsync(nameof(AppSettings.KeepActivityDays), settings.KeepActivityDays.ToString(CultureInfo.InvariantCulture));
            await activities.RecordAsync(new(ActivityKind.Settings, "Change settings", "Saved on the Settings page", user.UserName()),
                $"Sync every {settings.SyncIntervalHours} hours, keep activity for {settings.KeepActivityDays} days");
            return Results.NoContent();
        });
    }

    public static async Task SetSettingAsync(this AppDbContext db, string key, string value)
    {
        var setting = await db.Settings.FindAsync(key);
        if (setting is null) db.Settings.Add(new AppSetting { Key = key, Value = value });
        else setting.Value = value;
        await db.SaveChangesAsync();
    }
}
