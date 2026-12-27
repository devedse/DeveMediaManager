using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Jobs;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Duplicates;

public static class DuplicateEndpoints
{
    /// <param name="Copy">Names with the same number are links to each other already.</param>
    public record FileDto(string Path, int Copy);
    public record SetDto(int Id, string Seen, long SizeBytes, long FreesBytes, int Copies, DuplicateState State, string? Explanation, IReadOnlyList<FileDto> Files);

    /// <param name="IsCurrent">False when something changed since the last check, so the list can be different now.</param>
    public record DuplicatesDto(bool HasMedia, bool IsCurrent, DateTime? CheckedAt, IReadOnlyList<SetDto> Sets);

    public static void MapDuplicateEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/duplicates");
        group.MapGet("", async (AppDbContext db, MediaDisk disk, ListState lists, CancellationToken ct) => new DuplicatesDto(disk.IsThere, await lists.IsCurrentAsync(FeatureCatalog.Duplicates, ct), await SyncWorker.GetDateAsync(db, DuplicateFinder.CheckedAtSetting, ct),
            (await db.DuplicateSets.AsNoTracking().OrderByDescending(s => s.FreesBytes).ThenByDescending(s => s.SizeBytes).ToListAsync(ct)).Select(s =>
            {
                var ids = s.Files.Select(f => f.FileId).Distinct().ToList();
                return new SetDto(s.Id, DuplicateFinder.SeenOf(s), s.SizeBytes, s.FreesBytes, ids.Count, s.State, s.Explanation, s.Files.Select(f => new FileDto(f.Path, ids.IndexOf(f.FileId) + 1)).ToList());
            }).ToList()));

        group.MapPost("/check", async (JobQueue jobs, ClaimsPrincipal user, CancellationToken ct) =>
        {
            await jobs.AddAsync([DuplicateFinder.CreateCheck("Started manually", user.UserName())], ct);
            return Results.Accepted();
        });

        group.MapPost("/link", async (IReadOnlyList<int> ids, AppDbContext db, JobQueue jobs, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var found = await db.DuplicateSets.AsNoTracking().Where(s => ids.Contains(s.Id) && s.State == DuplicateState.Found).OrderByDescending(s => s.FreesBytes).ToListAsync(ct);
            if (found.Count == 0 || found.Count != ids.Distinct().Count()) return Results.Problem("Some of these duplicates no longer exist. Review the updated list and try again.", statusCode: StatusCodes.Status400BadRequest);
            var together = $"by-hand:{Guid.NewGuid():N}";
            return Results.Ok(new { Added = await jobs.AddAsync(found.Select(s => DuplicateFinder.CreateJob(s, false, user.UserName(), together)).ToList(), ct) });
        });
    }
}
