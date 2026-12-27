using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

public static class LibraryEndpoints
{
    /// <param name="SyncedAt">When everything was last copied without problems.</param>
    /// <param name="Problems">The names of the services that could not be read the last time.</param>
    public record SyncStatus(bool Busy, DateTime? SyncedAt, DateTime? AttemptedAt, IReadOnlyList<string> Problems);

    public static void MapLibraryEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/library");

        group.MapGet("/{kind}", (MediaKind kind, string? timeZone, LibraryQuery query, CancellationToken ct) => query.GetAsync(kind, timeZone, ct));
        group.MapGet("/{kind}/last-year", (MediaKind kind, LibraryQuery query, CancellationToken ct) => query.GetLastYearAsync(kind, ct));
        group.MapGet("/items/{id:int}/plays", (int id, LibraryQuery query, CancellationToken ct) => query.GetPlaysAsync(id, ct));

        group.MapGet("/sync", async (AppDbContext db, SyncWorker worker, CancellationToken ct) => new SyncStatus(worker.IsBusy, await SyncWorker.GetDateAsync(db, LibrarySync.SyncedAtSetting, ct),
            await SyncWorker.GetDateAsync(db, LibrarySync.AttemptedAtSetting, ct), await db.ServiceConnections.Where(c => c.SyncProblem != null).OrderBy(c => c.Id).Select(c => c.Name).ToListAsync(ct)));
        group.MapPost("/sync", (SyncWorker worker, ClaimsPrincipal user) =>
        {
            worker.Request("Started manually", user.UserName());
            return Results.Accepted();
        });

        // The address has the version of the poster in it, so the browser can keep it for as long as it wants.
        group.MapGet("/items/{id:int}/poster", async (int id, PosterStore posters, HttpContext http, CancellationToken ct) =>
        {
            if (await posters.GetAsync(id, ct) is not { } poster) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'"; // An SVG can contain scripts.
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Bytes(poster.Bytes, poster.ContentType);
        });
    }
}
