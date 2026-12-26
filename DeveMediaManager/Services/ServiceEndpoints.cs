using System.Security.Claims;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services;

public static class ServiceEndpoints
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Credentials are left out on purpose: the browser only learns whether there are any.</summary>
    public record ConnectionDto(int Id, string Type, string Name, string Url, string? Username, bool HasApiKey, bool HasPassword, DateTime? CheckedAt, bool? CheckSucceeded, string? CheckMessage);
    public record ServicesDto(IEnumerable<ServiceDefinition> Definitions, IEnumerable<ConnectionDto> Connections);

    /// <summary>An empty key or password means that the stored one stays the same.</summary>
    public record ConnectionInput(string Type, string? Name, string? Url, string? ApiKey, string? Username, string? Password);
    public record TestResult(bool Succeeded, string Message);

    public static void MapServiceEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/services");

        group.MapGet("", async (AppDbContext db, IEnumerable<IServiceIntegration> integrations, CancellationToken ct) =>
            new ServicesDto(integrations.Select(i => i.Definition), (await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct)).Select(ToDto)));

        group.MapPost("/test", async (ConnectionInput input, int? id, AppDbContext db, ServiceStore store, SecretProtector secrets, CancellationToken ct) =>
        {
            var connection = id is null ? null : await db.ServiceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
            connection ??= new ServiceConnection { Type = input.Type, Name = "", Url = "" };
            return Apply(input, connection, store, secrets) is { } problem ? new TestResult(false, problem) : await TestAsync(connection, store, ct);
        });

        group.MapPost("", (ConnectionInput input, AppDbContext db, ServiceStore store, SecretProtector secrets, IActivityRunner activities, SyncWorker sync, ClaimsPrincipal user, CancellationToken ct) =>
            SaveAsync(new ServiceConnection { Type = input.Type, Name = "", Url = "" }, input, db, store, secrets, activities, sync, user, ct));

        group.MapPut("/{id:int}", async (int id, ConnectionInput input, AppDbContext db, ServiceStore store, SecretProtector secrets, IActivityRunner activities, SyncWorker sync, ClaimsPrincipal user, CancellationToken ct) =>
            await db.ServiceConnections.FindAsync([id], ct) is { } connection ? await SaveAsync(connection, input, db, store, secrets, activities, sync, user, ct) : Results.NotFound());

        group.MapDelete("/{id:int}", async (int id, AppDbContext db, IActivityRunner activities, ClaimsPrincipal user) =>
        {
            var connection = await db.ServiceConnections.FindAsync(id);
            if (connection is null) return Results.NotFound();
            db.ServiceConnections.Remove(connection);
            await db.SaveChangesAsync();
            await activities.RecordAsync(new(ActivityKind.Services, $"Disconnect {connection.Name}", "Removed on the Services page", user.UserName()),
                $"{connection.Name} is no longer connected. Nothing was changed in {connection.Name} itself.");
            return Results.NoContent();
        });
    }

    private static async Task<IResult> SaveAsync(ServiceConnection connection, ConnectionInput input, AppDbContext db, ServiceStore store, SecretProtector secrets,
        IActivityRunner activities, SyncWorker sync, ClaimsPrincipal user, CancellationToken ct)
    {
        var isNew = connection.Id == 0;
        if (Apply(input, connection, store, secrets) is { } problem) return Results.Problem(problem, statusCode: StatusCodes.Status400BadRequest);

        // Saved even when the test fails: a service that is down for a moment should not stop you from setting it up.
        var test = await TestAsync(connection, store, ct);
        connection.CheckedAt = DateTime.UtcNow;
        connection.CheckSucceeded = test.Succeeded;
        connection.CheckMessage = test.Message;
        if (isNew) db.ServiceConnections.Add(connection);
        await db.SaveChangesAsync(CancellationToken.None);

        await activities.RunAsync(new(ActivityKind.Services, $"{(isNew ? "Connect" : "Change")} {connection.Name}", "Saved on the Services page", user.UserName()), async log =>
        {
            log.Summarize(test.Succeeded ? $"Connected to {test.Message}" : $"Saved, but not working yet. {test.Message}");
            if (test.Succeeded) await log.InfoAsync($"Test succeeded: {test.Message}", connection.Url);
            else await log.WarnAsync($"Test failed: {test.Message}", connection.Url);
        });
        if (test.Succeeded) sync.Request($"{connection.Name} was {(isNew ? "connected" : "changed")}", user.UserName());
        return Results.Ok(ToDto(connection));
    }

    /// <summary>Returns what is wrong with the input, or null after copying it to the connection.</summary>
    private static string? Apply(ConnectionInput input, ServiceConnection connection, ServiceStore store, SecretProtector secrets)
    {
        var definition = store.FindIntegration(connection.Type)?.Definition;
        if (definition is null) return "This service isn't supported.";

        var url = input.Url?.Trim().TrimEnd('/') ?? "";
        if (url.Length > 0 && !url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")) return $"Enter an address like {definition.UrlExample}.";
        if (parsed.Query.Length > 0 || parsed.Fragment.Length > 0) return "Enter only the address, without anything after a ? or #.";

        connection.Url = url;
        connection.Name = string.IsNullOrWhiteSpace(input.Name) ? definition.Name : input.Name.Trim();
        if (definition.Credentials == CredentialKind.Login)
        {
            connection.Username = input.Username?.Trim();
            if (!string.IsNullOrEmpty(input.Password)) connection.EncryptedPassword = secrets.Protect(input.Password);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(input.ApiKey)) connection.EncryptedApiKey = secrets.Protect(input.ApiKey.Trim());
            if (connection.EncryptedApiKey is null) return definition.Credentials == CredentialKind.Token ? "Enter the token." : "Enter the API key.";
        }

        return null;
    }

    private static async Task<TestResult> TestAsync(ServiceConnection connection, ServiceStore store, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TestTimeout);
        try
        {
            return new TestResult(true, await store.FindIntegration(connection.Type)!.TestAsync(store.ToEndpoint(connection), timeout.Token));
        }
        catch (ServiceException ex)
        {
            return new TestResult(false, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new TestResult(false, $"{connection.Name} can't be reached: it took too long to answer. Check the address and port.");
        }
    }

    private static ConnectionDto ToDto(ServiceConnection c) => new(c.Id, c.Type, c.Name, c.Url, c.Username, c.EncryptedApiKey is not null, c.EncryptedPassword is not null, c.CheckedAt, c.CheckSucceeded, c.CheckMessage);
}
