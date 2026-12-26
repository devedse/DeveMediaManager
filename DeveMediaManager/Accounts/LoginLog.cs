using System.Collections.Concurrent;
using System.Net;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Accounts;

/// <summary>Writes to the activity log who logged in, and who tried. Attempts that belong together become one entry, so someone guessing passwords can't fill the log.</summary>
public sealed class LoginLog(IActivityRunner activities, IDbContextFactory<AppDbContext> dbFactory, TimeProvider time)
{
    private static readonly TimeSpan SameAttack = TimeSpan.FromHours(1);
    private readonly SemaphoreSlim _oneAtATime = new(1);
    private readonly ConcurrentDictionary<string, (long ActivityId, int Count, DateTimeOffset Last)> _failures = [];

    public async Task SucceededAsync(string username, IPAddress? address)
    {
        _failures.TryRemove(Describe(address), out _);
        await activities.RecordAsync(new(ActivityKind.Account, "Log in", "With username and password", username), $"Logged in from {Describe(address)}");
    }

    /// <param name="username">Null when there is no such account. What was entered is not logged: it could be a password in the wrong field.</param>
    public async Task FailedAsync(string? username, IPAddress? address)
    {
        var from = Describe(address);
        await _oneAtATime.WaitAsync();
        try
        {
            var now = time.GetUtcNow();
            foreach (var old in _failures.Where(f => now - f.Value.Last > SameAttack)) _failures.TryRemove(old.Key, out _);

            var tried = username is null ? "with a username that doesn't exist" : $"as {username}";
            if (_failures.TryGetValue(from, out var failure))
            {
                _failures[from] = failure = (failure.ActivityId, failure.Count + 1, now);
                await using var db = await dbFactory.CreateDbContextAsync();
                await db.Activities.Where(a => a.Id == failure.ActivityId).ExecuteUpdateAsync(set => set
                    .SetProperty(a => a.Summary, $"{failure.Count} failed attempts from {from}, the last one {tried}")
                    .SetProperty(a => a.FinishedAt, now.UtcDateTime));
                return;
            }

            var id = await activities.RecordAsync(new(ActivityKind.Account, "Failed login", "The username and password didn't match", "Someone"), $"Failed attempt from {from}, {tried}", ActivityStatus.Warning);
            _failures[from] = (id, 1, now);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private static string Describe(IPAddress? address) => address is null ? "an unknown address" : IPAddress.IsLoopback(address) ? "this computer" : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
}
