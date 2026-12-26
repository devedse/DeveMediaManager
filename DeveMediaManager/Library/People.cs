using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Library;

/// <summary>One way a service refers to a person.</summary>
/// <param name="Rank">How much this service is to be trusted for the name, the lowest first.</param>
public record PersonReference(int Rank, string UserName, long? AccountId, string? AccountName, DateTime LastSeen);

/// <summary>
/// Services show the same person under different names, and names change. Without this, someone could seem to have never
/// watched what they requested. A person is recognized by the number of their account, then by its name, and otherwise by
/// the name that is shown.
/// </summary>
public static class People
{
    /// <summary>Returns the name to show for every reference.</summary>
    public static Dictionary<PersonReference, string> Identify(IReadOnlyCollection<PersonReference> references)
    {
        var parent = new Dictionary<string, string>();
        string Root(string key) => parent.TryAdd(key, key) || parent[key] == key ? key : parent[key] = Root(parent[key]);

        foreach (var keys in references.Select(reference => Keys(reference).ToList()))
        {
            foreach (var key in keys.Skip(1)) parent[Root(key)] = Root(keys[0]);
            Root(keys[0]);
        }

        // Someone without a media server account, such as a local user of a request service, can only be recognized by name.
        var known = references.Where(HasAccount).ToList();
        foreach (var stranger in references.Where(reference => !HasAccount(reference)))
        {
            var sameName = known.Where(reference => IsSame(reference.UserName, stranger.UserName) || IsSame(reference.AccountName, stranger.UserName)).Select(reference => Root(Keys(reference).First())).Distinct().ToList();
            if (sameName.Count == 1) parent[Root(Keys(stranger).First())] = sameName[0];
        }

        var people = references.GroupBy(reference => Root(Keys(reference).First())).Select(person => (References: person.ToList(), Best: person.OrderBy(r => r.Rank).ThenByDescending(r => r.LastSeen).First()))
            .OrderBy(person => person.Best.Rank).ThenBy(person => person.References.Min(r => r.AccountId ?? long.MaxValue)).ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<PersonReference, string>();
        foreach (var (all, best) in people)
        {
            var name = best.UserName;
            if (used.Contains(name) && best.AccountName is { } account && !IsSame(account, name)) name = $"{best.UserName} ({account})";
            for (var number = 2; !used.Add(name); number++) name = $"{best.UserName} {number}";
            foreach (var reference in all) names[reference] = name;
        }

        return names;
    }

    /// <summary>Stores the name to show with every play and request.</summary>
    public static async Task UnifyAsync(AppDbContext db, IReadOnlySet<int> detailedSources, CancellationToken ct)
    {
        var plays = await db.MediaPlays.GroupBy(p => new { p.ServiceConnectionId, p.UserName, p.AccountId, p.AccountName })
            .Select(g => new { g.Key.ServiceConnectionId, g.Key.UserName, g.Key.AccountId, g.Key.AccountName, Last = g.Max(p => p.WatchedAt) }).ToListAsync(ct);
        var requests = await db.MediaRequests.GroupBy(r => new { r.UserName, r.AccountId, r.AccountName })
            .Select(g => new { g.Key.UserName, g.Key.AccountId, g.Key.AccountName, Last = g.Max(r => r.RequestedAt) }).ToListAsync(ct);
        var fromPlays = plays.Select(p => (p.ServiceConnectionId, Reference: new PersonReference(detailedSources.Contains(p.ServiceConnectionId) ? 0 : 1, p.UserName, p.AccountId, p.AccountName, p.Last))).ToList();
        var fromRequests = requests.Select(r => new PersonReference(2, r.UserName, r.AccountId, r.AccountName, r.Last)).ToList();
        var names = Identify([.. fromPlays.Select(p => p.Reference).Concat(fromRequests).Distinct()]);

        foreach (var (connectionId, r) in fromPlays)
        {
            var name = names[r];
            await db.MediaPlays.Where(p => p.ServiceConnectionId == connectionId && p.UserName == r.UserName && p.AccountId == r.AccountId && p.AccountName == r.AccountName && p.Person != name)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Person, name), ct);
        }

        foreach (var r in fromRequests)
        {
            var name = names[r];
            await db.MediaRequests.Where(q => q.UserName == r.UserName && q.AccountId == r.AccountId && q.AccountName == r.AccountName && q.Person != name).ExecuteUpdateAsync(set => set.SetProperty(q => q.Person, name), ct);
        }
    }

    private static bool HasAccount(PersonReference reference) => reference.AccountId is not null || reference.AccountName is not null;

    private static IEnumerable<string> Keys(PersonReference reference)
    {
        if (reference.AccountId is not null) yield return $"id {reference.AccountId}";
        if (reference.AccountName is not null) yield return $"account {reference.AccountName.ToLowerInvariant()}";
        if (!HasAccount(reference)) yield return $"name {reference.UserName.ToLowerInvariant()}";
    }

    private static bool IsSame(string? a, string? b) => a is not null && a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
