using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Jobs;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Leftovers;

public static class LeftoverEndpoints
{
    public record FileDto(string Path, long SizeBytes, string? UsedAt);
    public record LeftoverDto(string Path, string Name, string Client, LeftoverReason Reason, string Explanation, bool IsFolder, long SizeBytes, long FreesBytes, DateTime ChangedAt, bool CanGo, IReadOnlyList<FileDto> Files);
    public record LeftoversDto(bool HasMedia, IReadOnlyList<LeftoverDto> Items);

    public static void MapLeftoverEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/leftovers");
        group.MapGet("", async (AppDbContext db, MediaDisk disk, CancellationToken ct) =>
        {
            var names = await db.ServiceConnections.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
            var items = await db.Leftovers.AsNoTracking().OrderByDescending(l => l.SizeBytes).ToListAsync(ct);
            return new LeftoversDto(disk.IsThere, items.Where(l => names.ContainsKey(l.ServiceConnectionId)).Select(l => new LeftoverDto(l.Path, l.Name, names[l.ServiceConnectionId], l.Reason, l.Explanation, l.IsFolder, l.SizeBytes, l.FreesBytes, l.ChangedAt, l.CanGo,
                l.Files.OrderByDescending(f => f.SizeBytes).Take(100).Select(f => new FileDto(f.Path, f.SizeBytes, f.UsedAt)).ToList())).ToList());
        });

        group.MapPost("/check", async (JobQueue jobs, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await jobs.AddAsync([JobQueue.Create(JobKind.CheckLeftovers, new { }, "Look for leftovers", "Started by hand", user.UserName(), "check-leftovers")], ct);
            return Results.Accepted();
        });

        group.MapPost("/remove", async (IReadOnlyList<string> paths, AppDbContext db, JobQueue jobs, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var found = await db.Leftovers.AsNoTracking().Where(l => paths.Contains(l.Path)).ToListAsync(ct);
            if (found.Count == 0 || found.Count != paths.Distinct().Count()) return Results.Problem("Some of these are gone already. Look at the list again.", statusCode: StatusCodes.Status400BadRequest);
            if (found.FirstOrDefault(l => l.Reason == LeftoverReason.Busy) is { } busy) return Results.Problem($"{busy.Name} is still busy.", statusCode: StatusCodes.Status400BadRequest);
            var together = $"by-hand:{Guid.NewGuid():N}";
            return Results.Ok(new { Added = await jobs.AddAsync(found.Select(l => LeftoverCheck.CreateJob(l, false, user.UserName(), together)).ToList(), ct) });
        });
    }
}
