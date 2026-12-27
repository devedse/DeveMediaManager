using System.Security.Claims;
using System.Text.Json;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Infrastructure;

/// <summary>Stores choices made in the UI, such as the columns of a table, so they are the same on every device.</summary>
public static class PreferenceEndpoints
{
    private const int MaximumLength = 20_000;

    public static void MapPreferenceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/preferences", async (AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var id = user.UserId();
            var preferences = await db.UserPreferences.AsNoTracking().Where(p => p.UserId == id).ToListAsync(ct);
            return preferences.ToDictionary(p => p.Key, p => JsonSerializer.Deserialize<JsonElement>(p.Json));
        });

        api.MapPut("/preferences/{key:maxlength(100)}", async (string key, JsonElement value, AppDbContext db, ClaimsPrincipal user) =>
        {
            var json = value.GetRawText();
            if (json.Length > MaximumLength) return Results.Problem("This preference is too large to save.", statusCode: StatusCodes.Status400BadRequest);

            var id = user.UserId();
            var preference = await db.UserPreferences.FindAsync(id, key);
            if (preference is null) db.UserPreferences.Add(new UserPreference { UserId = id, Key = key, Json = json });
            else preference.Json = json;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }
}
