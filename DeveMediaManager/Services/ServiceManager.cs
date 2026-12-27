using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Services.PlexAccount;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services;

/// <summary>What the user entered. An empty key or password means that the stored one stays the same.</summary>
/// <param name="PlexSignIn">The sign-in that provides the token, instead of a token entered by hand.</param>
/// <param name="ServerId">The server that was chosen from the list of the Plex account. Null when the address was entered by hand.</param>
public record ConnectionInput(string Type, string? Name = null, string? Url = null, string? ApiKey = null, string? Username = null, string? Password = null, bool AcceptAnyCertificate = false,
    Guid? PlexSignIn = null, string? ServerId = null);

/// <param name="Invalid">What is wrong with the input. Null when it was saved.</param>
public record SaveResult(string? Invalid, ServiceConnection Connection, CheckResult? Check);

/// <summary>Adds, changes and removes services.</summary>
public sealed class ServiceManager(AppDbContext db, ServiceStore services, ServiceChecker checker, SecretProtector secrets, PlexSignIns signIns, PlexTvClient plex, IActivityRunner activities, SyncWorker sync, AutoPauser pauser, TimeProvider time)
{
    public async Task<CheckResult> TestAsync(ConnectionInput input, int? id, CancellationToken ct)
    {
        var connection = id is null ? null : await db.ServiceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        connection ??= new ServiceConnection { Type = input.Type, Name = "", Url = "" };
        return Apply(input, connection) is { } invalid ? new CheckResult(false, invalid) : await checker.TestAsync(connection, true, ct);
    }

    /// <param name="syncAfter">False when more services follow. Then the caller asks for the sync.</param>
    public Task<SaveResult> AddAsync(ConnectionInput input, string reason, string user, CancellationToken ct, bool syncAfter = true) =>
        SaveAsync(new ServiceConnection { Type = input.Type, Name = "", Url = "" }, input, reason, user, syncAfter, ct);

    public async Task<SaveResult?> ChangeAsync(int id, ConnectionInput input, string user, CancellationToken ct) =>
        await db.ServiceConnections.FindAsync([id], ct) is { } connection ? await SaveAsync(connection, input, "Saved on the Services page", user, true, ct) : null;

    public async Task<bool> RemoveAsync(int id, string user)
    {
        if (await db.ServiceConnections.FindAsync(id) is not { } connection) return false;
        using var pause = await sync.PauseAsync();

        var titles = await db.AllMediaItems.CountAsync(m => m.ServiceConnectionId == id);
        var plays = await db.MediaPlays.CountAsync(p => p.ServiceConnectionId == id);
        var requests = await db.MediaRequests.CountAsync(r => r.ServiceConnectionId == id);
        await pauser.PauseForAsync(connection, ServiceChange.Disconnected, user);
        await activities.RunAsync(new(ActivityKind.Services, $"Disconnect {connection.Name}", "Removed on the Services page", user), async log =>
        {
            db.ServiceConnections.Remove(connection);
            await db.SaveChangesAsync();
            if (titles + plays + requests > 0) await log.InfoAsync($"This app forgot what it had copied from {connection.Name}: {titles} titles, {plays} plays and {requests} requests");
            await SignOutAsync(connection);
            log.Summarize($"{connection.Name} is no longer connected. Nothing was changed in {connection.Name} itself.");
        });
        sync.Request($"{connection.Name} was disconnected", user);
        return true;
    }

    private async Task<SaveResult> SaveAsync(ServiceConnection connection, ConnectionInput input, string reason, string user, bool syncAfter, CancellationToken ct)
    {
        var isNew = connection.Id == 0;
        var old = new ServiceConnection { Type = connection.Type, Name = connection.Name, Url = connection.Url, EncryptedApiKey = connection.EncryptedApiKey, HasOwnSignIn = connection.HasOwnSignIn, ServerId = connection.ServerId };
        if ((Apply(input, connection) ?? await FindConflictAsync(connection, input, ct)) is { } invalid) return new SaveResult(invalid, connection, null);

        // Saved even when the test fails: a service that is down for a moment should not stop you from setting it up.
        var check = await checker.TestAsync(connection, true, ct);
        connection.CheckedAt = time.GetUtcNow().UtcDateTime;
        connection.CheckSucceeded = check.Succeeded;
        connection.CheckMessage = check.Message;
        connection.DownSince = check.Succeeded ? null : connection.CheckedAt;
        connection.ServerId = check.ServerId ?? input.ServerId ?? (connection.Url == old.Url ? connection.ServerId : null);
        connection.SyncProblem = null;
        // Before it is saved, because from then on a sync that is already running can use it.
        if (isNew || (connection.Url != old.Url && (old.ServerId is null || connection.ServerId != old.ServerId))) await pauser.PauseForAsync(connection, isNew ? ServiceChange.Connected : ServiceChange.Moved, user, CancellationToken.None);
        if (!isNew && old.Name != connection.Name) await pauser.FollowNameAsync(old.Name, connection.Name, user);
        if (isNew) db.ServiceConnections.Add(connection);
        await db.SaveChangesAsync(CancellationToken.None);
        if (old.EncryptedApiKey != connection.EncryptedApiKey) await SignOutAsync(old);

        await activities.RunAsync(new(ActivityKind.Services, $"{(isNew ? "Connect" : "Change")} {connection.Name}", reason, user), async log =>
        {
            log.Summarize(check.Succeeded ? $"Connected to {check.Message}" : $"Saved, but not working yet. {check.Message}");
            if (check.Succeeded) await log.InfoAsync($"Test succeeded: {check.Message}", connection.Url);
            else await log.WarnAsync($"Test failed: {check.Message}", connection.Url);
        });
        if (syncAfter && check.Succeeded && services.FindIntegration(connection.Type) is not IDownloadSource) sync.Request($"{connection.Name} was {(isNew ? "connected" : "changed")}", user);
        return new SaveResult(null, connection, check);
    }

    /// <summary>Returns what is wrong with the input, or null after copying it to the connection.</summary>
    private string? Apply(ConnectionInput input, ServiceConnection connection)
    {
        var definition = services.FindIntegration(connection.Type)?.Definition;
        if (definition is null) return "This service isn't supported.";

        var url = input.Url?.Trim().TrimEnd('/') ?? "";
        if (url.Length == 0) return "Enter the address.";
        if (!url.Contains("://")) url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")) return $"That is not an address. It looks like http://192.168.1.10:{definition.DefaultPort}.";
        if (parsed.UserInfo.Length > 0) return "Enter the address without a username and password in it.";
        if (parsed.Query.Length > 0 || parsed.Fragment.Length > 0) return "Enter only the address, without anything after a ? or #.";

        connection.Url = url;
        connection.Name = string.IsNullOrWhiteSpace(input.Name) ? definition.Name : input.Name.Trim();
        connection.AcceptAnyCertificate = input.AcceptAnyCertificate;
        connection.FollowsServer = input.ServerId is not null;
        return definition.Credentials switch
        {
            CredentialKind.Login => ApplyLogin(input, connection),
            CredentialKind.LoginOrApiKey when !string.IsNullOrWhiteSpace(input.ApiKey) => ApplyKey(input.ApiKey, connection),
            CredentialKind.LoginOrApiKey => string.IsNullOrWhiteSpace(input.Username) && connection.EncryptedApiKey is not null ? null : ApplyLogin(input, connection),
            CredentialKind.PlexSignIn when input.PlexSignIn is { } signIn => ApplySignIn(signIn, connection),
            _ => ApplyKey(input.ApiKey, connection)
        };
    }

    private string? ApplyLogin(ConnectionInput input, ServiceConnection connection)
    {
        connection.EncryptedApiKey = null;
        connection.Username = input.Username?.Trim();
        if (!string.IsNullOrEmpty(input.Password)) connection.EncryptedPassword = secrets.Protect(input.Password);
        return null; // Both can be empty: some people turn the login off for their own network.
    }

    private string? ApplyKey(string? key, ServiceConnection connection)
    {
        if (string.IsNullOrWhiteSpace(key)) return connection.EncryptedApiKey is not null ? null : connection.Type == "plex" ? "Sign in with Plex first, or enter a token." : "Enter the API key.";
        connection.EncryptedApiKey = secrets.Protect(key.Trim());
        connection.HasOwnSignIn = false;
        connection.Username = null;
        connection.EncryptedPassword = null;
        return null;
    }

    private string? ApplySignIn(Guid id, ServiceConnection connection)
    {
        if (signIns.Find(id)?.Token is not { } token) return "The sign-in at Plex took too long. Start it again.";
        connection.EncryptedApiKey = secrets.Protect(token);
        connection.HasOwnSignIn = true;
        return null;
    }

    private async Task<string?> FindConflictAsync(ServiceConnection connection, ConnectionInput input, CancellationToken ct)
    {
        var others = await db.ServiceConnections.AsNoTracking().Where(c => c.Id != connection.Id).ToListAsync(ct);
        if (others.FirstOrDefault(c => c.Type == connection.Type && c.Url.Equals(connection.Url, StringComparison.OrdinalIgnoreCase)) is { } same) return $"This address is already connected as {same.Name}.";
        if (!others.Any(c => c.Name.Equals(connection.Name, StringComparison.OrdinalIgnoreCase))) return null;
        if (!string.IsNullOrWhiteSpace(input.Name) && connection.Id != 0) return $"There is already a service called {connection.Name}. Choose another name.";

        // Names show up in lists and in the log, so they have to tell the servers apart.
        var name = connection.Name;
        for (var number = 2; others.Any(c => c.Name.Equals(connection.Name, StringComparison.OrdinalIgnoreCase)); number++) connection.Name = $"{name} {number}";
        return null;
    }

    /// <summary>Ends our own sign-in at Plex, unless another connection still uses it.</summary>
    private async Task SignOutAsync(ServiceConnection connection)
    {
        if (!connection.HasOwnSignIn) return;
        try
        {
            if (services.ToEndpoint(connection).ApiKey is not { } token) return;
            var others = await db.ServiceConnections.AsNoTracking().Where(c => c.HasOwnSignIn).ToListAsync();
            if (others.Any(other => services.ToEndpoint(other).ApiKey == token)) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await plex.SignOutAsync(token, timeout.Token);
        }
        catch (Exception ex) when (ex is ServiceException or OperationCanceledException)
        {
            // It is only tidying up. The user can still end it under Authorized Devices in their Plex account.
        }
    }
}
