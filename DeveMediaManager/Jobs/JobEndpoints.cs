using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Jobs;

public static class JobEndpoints
{
    /// <param name="Payload">What it is about, so a page can show which of its rows are being worked on.</param>
    public record JobDto(long Id, JobKind Kind, string Title, string GroupKey, bool IsRunning, System.Text.Json.JsonElement Payload);

    /// <param name="Version">Another one after every job that is done.</param>
    public record JobsDto(string Version, JobProblem? Problem, IReadOnlyList<JobDto> Jobs);

    public static void MapJobEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/jobs");

        group.MapGet("", async (AppDbContext db, JobQueue queue, CancellationToken ct) =>
        {
            // The version first: a job that is done in between then shows up the next time, instead of never.
            var (version, problem) = (queue.Version, queue.LastProblem);
            var jobs = await db.Jobs.AsNoTracking().OrderBy(j => j.Id).ToListAsync(ct);
            return new JobsDto(version, problem, [.. jobs.Select(j => new JobDto(j.Id, j.Kind, j.Title, j.GroupKey, j.StartedAt != null, System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(j.PayloadJson)))]);
        });

        // Everything that didn't start yet. What is busy is finished first, so nothing is left halfway.
        group.MapDelete("", async (AppDbContext db, IActivityRunner activities, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var stopped = await db.Jobs.Where(j => j.StartedAt == null).ExecuteDeleteAsync(ct);
            if (stopped > 0) await activities.RecordAsync(new(ActivityKind.Settings, "Cancel the queue", "Cancelled manually", user.UserName()), $"Cancelled {Text.Count(stopped, "job")} before {(stopped == 1 ? "it" : "they")} started. Nothing was changed.");
            return Results.NoContent();
        });
    }
}
