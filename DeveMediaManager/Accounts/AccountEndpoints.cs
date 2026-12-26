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

    public static void MapAccountEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/account");

        group.MapGet("", async (AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
            new AccountStatus(!await db.Users.AnyAsync(ct), user.Identity?.Name)).AllowAnonymous();

        group.MapPost("/setup", async (Credentials credentials, AppDbContext db, HttpContext http, IActivityRunner activities) =>
        {
            var username = credentials.Username?.Trim() ?? "";
            if (username.Length == 0) return Problem("Choose a username.");
            if ((credentials.Password?.Length ?? 0) < MinimumPasswordLength) return Problem($"Use at least {MinimumPasswordLength} characters for the password.");

            await SetupLock.WaitAsync();
            try
            {
                if (await db.Users.AnyAsync()) return Problem("There is already an account. Log in instead.");
                var user = new AppUser { Username = username, PasswordHash = "", SecurityStamp = NewStamp() };
                user.PasswordHash = Hasher.HashPassword(user, credentials.Password!);
                db.Users.Add(user);
                await db.SaveChangesAsync();
                await SignInAsync(http, user);
            }
            finally
            {
                SetupLock.Release();
            }

            await activities.RecordAsync(new(ActivityKind.Account, "Create account", "The app was opened for the first time", username), $"Account \"{username}\" created");
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting(LoginRateLimit);

        group.MapPost("/login", async (Credentials credentials, AppDbContext db, HttpContext http) =>
        {
            var username = credentials.Username?.Trim() ?? "";
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username);
            var result = Hasher.VerifyHashedPassword(user!, user?.PasswordHash ?? UnusedHash, credentials.Password ?? "");
            if (user is null || result == PasswordVerificationResult.Failed) return Problem("That username and password don't match.");

            await SignInAsync(http, user);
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
            if (Hasher.VerifyHashedPassword(user, user.PasswordHash, change.CurrentPassword ?? "") == PasswordVerificationResult.Failed) return Problem("The current password is not correct.");
            if ((change.NewPassword?.Length ?? 0) < MinimumPasswordLength) return Problem($"Use at least {MinimumPasswordLength} characters for the password.");

            user.PasswordHash = Hasher.HashPassword(user, change.NewPassword!);
            user.SecurityStamp = NewStamp();
            await db.SaveChangesAsync();
            await SignInAsync(http, user);
            await activities.RecordAsync(new(ActivityKind.Account, "Change password", "Changed on the Settings page", user.Username), "Password changed; other sessions were logged out");
            return Results.NoContent();
        }).RequireRateLimiting(LoginRateLimit);
    }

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
