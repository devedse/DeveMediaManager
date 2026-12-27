using System.Security.Cryptography;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Accounts;

/// <summary>For someone who forgot their password: whoever can run a command in the container owns the app anyway.</summary>
public static class PasswordReset
{
    public const string Command = "reset-password";

    public static async Task<int> RunAsync(IServiceProvider services, string? username, TextWriter output)
    {
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var users = await db.Users.ToListAsync();
        if (users.Count == 0)
        {
            await output.WriteLineAsync("There is no account yet. Open DeveMediaManager in your browser to create one.");
            return 1;
        }

        var user = username is null ? (users.Count == 1 ? users[0] : null) : users.Find(username);
        if (user is null)
        {
            await output.WriteLineAsync($"{(username is null ? "There is more than one account" : $"There is no account with the name {username}")}. Add one of these to the command: {string.Join(", ", users.Select(u => u.Username))}");
            return 1;
        }

        var password = RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 16); // Without characters that look alike.
        AccountEndpoints.SetPassword(user, password);
        await db.SaveChangesAsync();
        await services.GetRequiredService<IActivityRunner>().RecordAsync(new(ActivityKind.Account, "Reset password", "Requested on the command line", "Command line"), $"Reset the password of {user.Username}. All sessions were logged out");
        await output.WriteLineAsync($"The new password of {user.Username} is: {password}");
        await output.WriteLineAsync("Log in with it and change it on the Settings page.");
        return 0;
    }
}
