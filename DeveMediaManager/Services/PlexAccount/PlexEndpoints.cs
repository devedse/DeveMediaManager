using System.Net;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services.PlexAccount;

public static class PlexEndpoints
{
    public record SignInDto(Guid Id, string Url);
    public record SignInStatusDto(bool SignedIn);

    public static void MapPlexEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/plex");

        group.MapPost("/sign-in", (PlexTvClient plex, PlexSignIns signIns, CancellationToken ct) => TryAsync(async () =>
        {
            var (pin, url) = await plex.StartSignInAsync(ct);
            return Results.Ok(new SignInDto(signIns.Add(pin).Id, url));
        }));

        group.MapGet("/sign-in/{id:guid}", (Guid id, PlexTvClient plex, PlexSignIns signIns, CancellationToken ct) => TryAsync(async () =>
        {
            var gone = Results.Problem("This sign-in took too long. Start it again.", statusCode: StatusCodes.Status410Gone);
            if (signIns.Find(id) is not { } signIn) return gone;
            try
            {
                signIn.Token ??= await plex.FindTokenAsync(signIn.Pin, ct);
            }
            catch (ServiceException ex) when (ex.Status == HttpStatusCode.NotFound)
            {
                return gone; // Plex forgot the code, which it does after a while.
            }

            return Results.Ok(new SignInStatusDto(signIn.Token is not null));
        }));

        group.MapGet("/sign-in/{id:guid}/servers", (Guid id, PlexTvClient plex, PlexSignIns signIns, CancellationToken ct) => TryAsync(async () =>
            signIns.Find(id)?.Token is { } token ? Results.Ok(await plex.GetServersAsync(token, ct)) : Results.NotFound()));

        // For choosing another server or address without signing in again.
        group.MapGet("/connections/{id:int}/servers", (int id, AppDbContext db, ServiceStore services, PlexTvClient plex, CancellationToken ct) => TryAsync(async () =>
            await db.ServiceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.Type == "plex", ct) is { } connection && services.ToEndpoint(connection).ApiKey is { } token
                ? Results.Ok(await plex.GetServersAsync(token, ct))
                : Results.NotFound()));
    }

    private static async Task<IResult> TryAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ServiceException ex)
        {
            return Results.Problem(ex.Problem == ServiceProblem.Refused ? "Plex does not accept this sign-in anymore. Sign in again." : ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
