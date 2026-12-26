using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Activities;

public static class ActivityEndpoints
{
    private const int PageSize = 50;

    public record ActivityDto(long Id, ActivityKind Kind, ActivityStatus Status, string Title, string Reason, string TriggeredBy,
        string? Summary, DateTime StartedAt, DateTime? FinishedAt, long BytesFreed, int StepCount);
    public record ActivityPage(IReadOnlyList<ActivityDto> Items, bool HasMore);
    public record StepDto(long Id, DateTime At, ActivityLevel Level, string Message, string? Path, long? Bytes);

    public static void MapActivityEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/activity");

        group.MapGet("", async (AppDbContext db, ActivityKind? kind, ActivityStatus? status, long? before, CancellationToken ct) =>
        {
            var query = db.Activities.AsNoTracking();
            if (kind is not null) query = query.Where(a => a.Kind == kind);
            if (status is not null) query = query.Where(a => a.Status == status);
            if (before is not null) query = query.Where(a => a.Id < before);

            var items = await query.OrderByDescending(a => a.Id).Take(PageSize + 1)
                .Select(a => new ActivityDto(a.Id, a.Kind, a.Status, a.Title, a.Reason, a.TriggeredBy, a.Summary, a.StartedAt, a.FinishedAt, a.BytesFreed, a.Steps.Count))
                .ToListAsync(ct);
            return new ActivityPage(items.Take(PageSize).ToList(), items.Count > PageSize);
        });

        group.MapGet("/{id:long}/steps", async (AppDbContext db, long id, CancellationToken ct) =>
            await db.ActivitySteps.AsNoTracking().Where(s => s.ActivityId == id).OrderBy(s => s.Id)
                .Select(s => new StepDto(s.Id, s.At, s.Level, s.Message, s.Path, s.Bytes)).ToListAsync(ct));
    }
}
