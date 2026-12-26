using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

public static class LibraryEndpoints
{
    public record SyncStatus(bool Busy, DateTime? SyncedAt);

    public static void MapLibraryEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/library");

        group.MapGet("/{kind}", (MediaKind kind, LibraryQuery query, CancellationToken ct) => query.GetAsync(kind, ct));
        group.MapGet("/{kind}/last-year", (MediaKind kind, LibraryQuery query, CancellationToken ct) => query.GetLastYearAsync(kind, ct));
        group.MapGet("/items/{id:int}/plays", (int id, LibraryQuery query, CancellationToken ct) => query.GetPlaysAsync(id, ct));

        group.MapGet("/sync", async (AppDbContext db, SyncWorker worker, CancellationToken ct) => new SyncStatus(worker.IsBusy, await SyncWorker.GetSyncedAtAsync(db, ct)));
        group.MapPost("/sync", (SyncWorker worker, ClaimsPrincipal user) =>
        {
            worker.Request("Started by hand", user.UserName());
            return Results.Accepted();
        });

        // Passed on by the app, because the browser must not get the API key and may not be able to reach the service.
        group.MapGet("/items/{id:int}/poster", async (int id, AppDbContext db, ServiceStore services, HttpContext http, CancellationToken ct) =>
        {
            var item = await db.MediaItems.AsNoTracking().Include(m => m.ServiceConnection).FirstOrDefaultAsync(m => m.Id == id, ct);
            if (item is null || services.FindIntegration(item.ServiceConnection!.Type) is not ILibrarySource source) return Results.NotFound();
            try
            {
                using var response = await source.GetPosterAsync(services.ToEndpoint(item.ServiceConnection), item.ExternalId, ct);
                var type = response.Content.Headers.ContentType?.MediaType;
                if (type is null || !type.StartsWith("image/", StringComparison.Ordinal)) return Results.NotFound();
                var image = await response.Content.ReadAsByteArrayAsync(ct);
                http.Response.Headers.CacheControl = "private, max-age=604800";
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'"; // An SVG can contain scripts.
                return Results.Bytes(image, type);
            }
            catch (ServiceException)
            {
                return Results.NotFound();
            }
        });
    }
}
