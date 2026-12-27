using System.Text.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Services.PlexAccount;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services;

/// <param name="Message">What answered, or what is wrong.</param>
/// <param name="SuggestedUrl">An address that will probably work.</param>
public record CheckResult(bool Succeeded, string Message, ServiceProblem? Problem = null, string? SuggestedUrl = null, string? ServerId = null);

/// <summary>Tests whether services work, and keeps track of that.</summary>
public sealed class ServiceChecker(AppDbContext db, ServiceStore services, PlexTvClient plex, IActivityRunner activities, TimeProvider time, ILogger<ServiceChecker> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <param name="byUser">False when the app checks by itself.</param>
    public async Task<CheckResult> TestAsync(ServiceConnection connection, bool byUser, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            var info = await services.FindIntegration(connection.Type)!.TestAsync(services.ToEndpoint(connection) with { IsTriedByUser = byUser }, timeout.Token);
            return new CheckResult(true, info.Description, ServerId: info.ServerId);
        }
        catch (ServiceException ex)
        {
            return new CheckResult(false, ex.Message, ex.Problem, ex.SuggestedUrl);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new CheckResult(false, $"Unable to connect to {connection.Name}: the connection timed out. Check the address and port.", ServiceProblem.Unreachable);
        }
    }

    /// <summary>Checks every service. Returns the names of those that work again after not working for a while.</summary>
    public async Task<IReadOnlyList<string>> CheckAllAsync(CancellationToken ct)
    {
        var connections = (await db.ServiceConnections.ToListAsync(ct)).Where(c => services.FindIntegration(c.Type) is not null).ToList();
        var results = await Task.WhenAll(connections.Select(async connection =>
        {
            var result = await TestAsync(connection, false, ct);
            var newAddress = result.Succeeded || !connection.FollowsServer ? null : await FindNewAddressAsync(connection, ct);
            return (connection, connection.Url, result, newAddress);
        }));

        var recovered = new List<string>();
        foreach (var (connection, testedUrl, result, newAddress) in results)
        {
            // Changed or removed by the user in the meantime: then this result says nothing anymore.
            await db.Entry(connection).ReloadAsync(ct);
            if (db.Entry(connection).State == EntityState.Detached || connection.Url != testedUrl) continue;

            if (newAddress is not null)
            {
                connection.Url = newAddress;
                await activities.RecordAsync(new(ActivityKind.Services, $"New address for {connection.Name}", $"The server no longer responds at {testedUrl}", ActivityStart.Schedule),
                    $"Plex reports that this server is now at {newAddress}. DeveMediaManager uses that address from now on.");
            }

            if (await ApplyAsync(connection, newAddress is null ? result : await TestAsync(connection, false, ct))) recovered.Add(connection.Name);
        }

        return recovered;
    }

    /// <summary>Stores the result. Problems are only logged when they last, so a restart of a service doesn't fill the log.</summary>
    private async Task<bool> ApplyAsync(ServiceConnection connection, CheckResult result)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var wasFailing = connection.CheckSucceeded == false;
        var previousCheck = connection.CheckedAt;
        var downSince = connection.DownSince;
        connection.CheckedAt = now;
        connection.CheckSucceeded = result.Succeeded;
        connection.CheckMessage = result.Message;
        connection.ServerId = result.ServerId ?? connection.ServerId;
        connection.DownSince = result.Succeeded ? null : wasFailing ? downSince ?? previousCheck ?? now : null;
        await db.SaveChangesAsync();

        if (result.Succeeded && downSince is not null)
        {
            await activities.RecordAsync(new(ActivityKind.Services, $"{connection.Name} is available again", "Services are checked every few minutes", ActivityStart.Schedule), $"It was unavailable {Describe(now - downSince.Value)}. {result.Message}");
            return true;
        }

        if (!result.Succeeded && downSince is null && connection.DownSince is not null)
        {
            await activities.RecordAsync(new(ActivityKind.Services, $"{connection.Name} is unavailable", "Services are checked every few minutes", ActivityStart.Schedule), result.Message, ActivityStatus.Warning);
        }

        return false;
    }

    /// <summary>A server that was chosen from the account of the user can be found again after it got another address.</summary>
    private async Task<string?> FindNewAddressAsync(ServiceConnection connection, CancellationToken ct)
    {
        try
        {
            if (connection.ServerId is null || services.ToEndpoint(connection).ApiKey is not { } token) return null;
            var server = (await plex.GetServersAsync(token, ct)).FirstOrDefault(server => server.Id == connection.ServerId);
            var address = server?.Addresses.FirstOrDefault()?.Url;
            return address == connection.Url ? null : address;
        }
        catch (Exception ex) when (ex is ServiceException or JsonException)
        {
            logger.LogInformation(ex, "No new address found for {Service}", connection.Name);
            return null;
        }
    }

    private static string Describe(TimeSpan duration) => duration.TotalMinutes < 90 ? $"for {Math.Max(1, (int)duration.TotalMinutes)} minutes" : duration.TotalHours < 36 ? $"for {(int)Math.Round(duration.TotalHours)} hours" : $"for {(int)Math.Round(duration.TotalDays)} days";
}
