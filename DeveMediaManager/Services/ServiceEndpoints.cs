using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Data;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services;

public static class ServiceEndpoints
{
    /// <summary>Credentials are left out on purpose: the browser only learns whether there are any.</summary>
    public record ConnectionDto(int Id, string Type, string Name, string Url, string? Username, bool HasApiKey, bool HasPassword, bool AcceptAnyCertificate, string? ServerId, bool FollowsServer,
        DateTime? CheckedAt, bool? CheckSucceeded, string? CheckMessage, DateTime? DownSince, DateTime? SyncedAt, string? SyncProblem);
    public record ServicesDto(IEnumerable<ServiceDefinition> Definitions, IEnumerable<ConnectionDto> Connections);
    public record TestDto(bool Succeeded, string Message, ServiceProblem? Problem, string? SuggestedUrl);

    public static void MapServiceEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/services");

        group.MapGet("", (AppDbContext db, IEnumerable<IServiceIntegration> integrations, CancellationToken ct) => GetAsync(db, integrations, ct));

        group.MapPost("/check", async (ServiceMonitor monitor, AppDbContext db, IEnumerable<IServiceIntegration> integrations, CancellationToken ct) =>
        {
            await monitor.CheckAsync(ct);
            return await GetAsync(db, integrations, ct);
        });

        group.MapPost("/test", async (ConnectionInput input, int? id, ServiceManager manager, CancellationToken ct) =>
        {
            var result = await manager.TestAsync(input, id, ct);
            return new TestDto(result.Succeeded, result.Message, result.Problem, result.SuggestedUrl);
        });

        group.MapPost("", async (ConnectionInput input, ServiceManager manager, ClaimsPrincipal user, CancellationToken ct) =>
            ToResult(await manager.AddAsync(input, "Saved on the Services page", user.UserName(), ct)));

        group.MapPut("/{id:int}", async (int id, ConnectionInput input, ServiceManager manager, ClaimsPrincipal user, CancellationToken ct) => ToResult(await manager.ChangeAsync(id, input, user.UserName(), ct)));

        group.MapGet("/{id:int}/libraries", async (int id, ServerLibraries libraries, CancellationToken ct) =>
        {
            try
            {
                return await libraries.GetAsync(id, ct) is { } found ? Results.Ok(found) : Results.NotFound();
            }
            catch (ServiceException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapPut("/{id:int}/libraries", async (int id, IReadOnlyList<string> leftOut, ServerLibraries libraries, ClaimsPrincipal user, CancellationToken ct) =>
        {
            try
            {
                return await libraries.LeaveOutAsync(id, leftOut, user.UserName(), ct) is { } problem ? Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest) : Results.NoContent();
            }
            catch (ServiceException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapDelete("/{id:int}", async (int id, ServiceManager manager, ClaimsPrincipal user) => await manager.RemoveAsync(id, user.UserName()) ? Results.NoContent() : Results.NotFound());
    }

    private static async Task<ServicesDto> GetAsync(AppDbContext db, IEnumerable<IServiceIntegration> integrations, CancellationToken ct) =>
        new(integrations.Select(i => i.Definition), (await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct)).Select(ToDto));

    private static IResult ToResult(SaveResult? result) => result switch
    {
        null => Results.NotFound(),
        { Invalid: { } invalid } => Results.Problem(invalid, statusCode: StatusCodes.Status400BadRequest),
        _ => Results.Ok(ToDto(result.Connection))
    };

    private static ConnectionDto ToDto(ServiceConnection c) => new(c.Id, c.Type, c.Name, c.Url, c.Username, c.EncryptedApiKey is not null, c.EncryptedPassword is not null, c.AcceptAnyCertificate, c.ServerId, c.FollowsServer,
        c.CheckedAt, c.CheckSucceeded, c.CheckMessage, c.DownSince, c.SyncedAt, c.SyncProblem);
}
