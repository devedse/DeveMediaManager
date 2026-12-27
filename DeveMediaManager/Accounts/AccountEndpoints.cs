using System.Security.Claims;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Accounts;

public static class AccountEndpoints
{
    public const string LoginRateLimit = "login";
    private const string StampClaim = "stamp";
    private const int MinimumPasswordLength = 8;
    private static readonly PasswordHasher<AppUser> Hasher = new();
    private static readonly SemaphoreSlim SetupLock = new(1, 1);

    // Compared against when the user name does not exist, so that takes as long as a wrong password.
    private static readonly string UnusedHash = Hasher.HashPassword(null!, Guid.NewGuid().ToString());

    public record AccountStatus(bool SetupRequired, string? Username);
    public record Credentials(string Username, string Password);
    public record PasswordChange(string CurrentPassword, string NewPassword);
    public record UserDto(int Id, string Username, bool IsYou);

    public static void MapAccountEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/account");

        group.MapGet("", async (AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
            new AccountStatus(!await db.Users.AnyAsync(ct), user.Identity?.Name)).AllowAnonymous();

        group.MapPost("/setup", async (Credentials credentials, AppDbContext db, HttpContext http, IActivityRunner activities) =>
        {
            var username = credentials.Username?.Trim() ?? "";
            if (FindProblem(username, credentials.Password) is { } problem) return Problem(problem);

            await SetupLock.WaitAsync();
            try
            {
                if (await db.Users.AnyAsync()) return Problem("An account already exists. Log in instead.");
                var user = Create(username, credentials.Password!);
                db.Users.Add(user);
                await db.SaveChangesAsync();
                await SignInAsync(http, user);
            }
            finally
            {
                SetupLock.Release();
            }

            await activities.RecordAsync(new(ActivityKind.Account, "Create account", "First start", username), $"Account \"{username}\" created");
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting(LoginRateLimit);

        group.MapPost("/login", async (Credentials credentials, AppDbContext db, HttpContext http, LoginLog log) =>
        {
            var user = (await db.Users.ToListAsync()).Find(credentials.Username);
            var result = Hasher.VerifyHashedPassword(user!, user?.PasswordHash ?? UnusedHash, credentials.Password ?? "");
            if (user is null || result == PasswordVerificationResult.Failed)
            {
                await log.FailedAsync(user?.Username, http.Connection.RemoteIpAddress);
                return Problem("Incorrect username or password.");
            }

            await SignInAsync(http, user);
            await log.SucceededAsync(user.Username, http.Connection.RemoteIpAddress);
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting(LoginRateLimit);

        group.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.NoContent();
        });

        group.MapPost("/password", async (PasswordChange change, AppDbContext db, HttpContext http, IActivityRunner activities) =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == http.User.UserId());
            if (Hasher.VerifyHashedPassword(user, user.PasswordHash, change.CurrentPassword ?? "") == PasswordVerificationResult.Failed) return Problem("The current password is incorrect.");
            if (FindProblem(user.Username, change.NewPassword) is { } problem) return Problem(problem);

            SetPassword(user, change.NewPassword!);
            await db.SaveChangesAsync();
            await SignInAsync(http, user);
            await activities.RecordAsync(new(ActivityKind.Account, "Change password", "Changed on the Settings page", user.Username), "Password changed. All other sessions were logged out");
            return Results.NoContent();
        }).RequireRateLimiting(LoginRateLimit);

        // Everyone with an account can do everything, so also add and remove accounts.
        group.MapGet("/users", async (AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
            (await db.Users.AsNoTracking().OrderBy(u => u.Id).ToListAsync(ct)).Select(u => new UserDto(u.Id, u.Username, u.Id == user.UserId())));

        group.MapPost("/users", async (Credentials credentials, AppDbContext db, ClaimsPrincipal user, IActivityRunner activities) =>
        {
            var username = credentials.Username?.Trim() ?? "";
            if (FindProblem(username, credentials.Password) is { } problem) return Problem(problem);
            if ((await db.Users.AsNoTracking().ToListAsync()).Find(username) is not null) return Problem($"An account with the name {username} already exists.");

            var added = Create(username, credentials.Password!);
            db.Users.Add(added);
            await db.SaveChangesAsync();
            await activities.RecordAsync(new(ActivityKind.Account, "Add account", "Added on the Settings page", user.UserName()), $"{username} can now log in");
            return Results.Ok(new UserDto(added.Id, added.Username, false));
        });

        group.MapDelete("/users/{id:int}", async (int id, AppDbContext db, ClaimsPrincipal user, IActivityRunner activities) =>
        {
            // That also means that there is always one left.
            if (id == user.UserId()) return Problem("You can't remove your own account. Ask someone else with an account to do it.");
            if (await db.Users.FindAsync(id) is not { } removed) return Results.NotFound();
            await db.UserPreferences.Where(p => p.UserId == id).ExecuteDeleteAsync();
            db.Users.Remove(removed);
            await db.SaveChangesAsync();
            await activities.RecordAsync(new(ActivityKind.Account, "Remove account", "Removed on the Settings page", user.UserName()), $"{removed.Username} can no longer log in");
            return Results.NoContent();
        });
    }

    /// <summary>Upper and lower case make no difference in a username.</summary>
    internal static AppUser? Find(this IReadOnlyList<AppUser> users, string? username) => users.FirstOrDefault(u => u.Username.Equals(username?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Also ends every session of this user.</summary>
    internal static void SetPassword(AppUser user, string password)
    {
        user.PasswordHash = Hasher.HashPassword(user, password);
        user.SecurityStamp = NewStamp();
    }

    private static AppUser Create(string username, string password)
    {
        var user = new AppUser { Username = username, PasswordHash = "", SecurityStamp = "" };
        SetPassword(user, password);
        return user;
    }

    private static string? FindProblem(string username, string? password) =>
        username.Length == 0 ? "Choose a username."
        : username.Length > 50 ? "The username can be at most 50 characters."
        : (password?.Length ?? 0) < MinimumPasswordLength ? $"The password must be at least {MinimumPasswordLength} characters." : null;

    public static int UserId(this ClaimsPrincipal user) => int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static string UserName(this ClaimsPrincipal user) => user.Identity!.Name!;

    /// <summary>Ends sessions of deleted accounts and of accounts whose password changed.</summary>
    public static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var stamp = context.Principal?.FindFirstValue(StampClaim);
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        if (stamp is null || !int.TryParse(id, out var userId) || !await db.Users.AnyAsync(u => u.Id == userId && u.SecurityStamp == stamp))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
        }
    }

    private static string NewStamp() => Guid.NewGuid().ToString("N");

    private static IResult Problem(string message) => Results.Problem(message, statusCode: StatusCodes.Status400BadRequest);

    private static Task SignInAsync(HttpContext http, AppUser user)
    {
        var identity = new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, user.Id.ToString()), new(ClaimTypes.Name, user.Username), new(StampClaim, user.SecurityStamp)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
    }
}
