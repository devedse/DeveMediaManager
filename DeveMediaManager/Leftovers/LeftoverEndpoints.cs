using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Jobs;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Leftovers;

public static class LeftoverEndpoints
{
    public record FileDto(string Path, long SizeBytes, string? UsedAt);
    /// <param name="Seen">Has to come back with what someone does with it, so nothing happens to what they didn't see.</param>
    public record LeftoverDto(string Path, string Seen, string Name, string Client, LeftoverReason Reason, string Explanation, bool IsFolder, long SizeBytes, long FreesBytes, DateTime ChangedAt, bool CanGo, IReadOnlyList<FileDto> Files);

    /// <param name="IsCurrent">False when something changed since the last check, so the list can be different now.</param>
    /// <param name="Problem">Why the last check couldn't find out what stayed behind. Null when it could.</param>
    public record LeftoversDto(bool HasMedia, bool IsCurrent, string? Problem, IReadOnlyList<LeftoverDto> Items);
    public record ChosenLeftover(string Path, string Seen);

    public static void MapLeftoverEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/leftovers");
        group.MapGet("", async (AppDbContext db, MediaDisk disk, ListState lists, CancellationToken ct) =>
        {
            var names = await db.ServiceConnections.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
            var items = await db.Leftovers.AsNoTracking().OrderByDescending(l => l.SizeBytes).ToListAsync(ct);
            return new LeftoversDto(disk.IsThere, await lists.IsCurrentAsync(FeatureCatalog.Leftovers, ct), await lists.GetProblemAsync(FeatureCatalog.Leftovers, ct), items.Where(l => names.ContainsKey(l.ServiceConnectionId)).Select(l => new LeftoverDto(l.Path, LeftoverCheck.SeenOf(l), l.Name, names[l.ServiceConnectionId], l.Reason, l.Explanation, l.IsFolder, l.SizeBytes, l.FreesBytes, l.ChangedAt, l.CanGo,
                l.Files.OrderByDescending(f => f.SizeBytes).Take(100).Select(f => new FileDto(f.Path, f.SizeBytes, f.UsedAt)).ToList())).ToList());
        });

        group.MapPost("/check", async (JobQueue jobs, MediaDisk disk, ClaimsPrincipal user, CancellationToken ct) =>
        {
            disk.Forget(); // Someone who asks for it may have just changed something on the disk.
            await jobs.AddAsync([JobQueue.Create(JobKind.CheckLeftovers, new { }, "Look for leftovers", "Started manually", user.UserName(), "check-leftovers")], ct);
            return Results.Accepted();
        });

        group.MapPost("/remove", async (IReadOnlyList<ChosenLeftover> chosen, AppDbContext db, JobQueue jobs, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var paths = chosen.Select(c => c.Path).ToList();
            var found = await db.Leftovers.AsNoTracking().Where(l => paths.Contains(l.Path)).ToListAsync(ct);
            if (found.Count == 0 || found.Count != paths.Distinct().Count()) return Results.Problem("Some of these leftovers no longer exist. Review the updated list and try again.", statusCode: StatusCodes.Status400BadRequest);
            if (found.FirstOrDefault(l => !chosen.Contains(new ChosenLeftover(l.Path, LeftoverCheck.SeenOf(l)))) is { } changed) return Results.Problem($"{changed.Name} has changed since the list was loaded. Review the updated list and try again.", statusCode: StatusCodes.Status400BadRequest);
            if (found.FirstOrDefault(l => l.Reason == LeftoverReason.Busy) is { } busy) return Results.Problem($"{busy.Name} can't be removed, because it may still be in use.", statusCode: StatusCodes.Status400BadRequest);
            var together = $"by-hand:{Guid.NewGuid():N}";
            return Results.Ok(new { Added = await jobs.AddAsync(found.Select(l => LeftoverCheck.CreateJob(l, false, user.UserName(), together)).ToList(), ct) });
        });
    }
}
