using System.Collections.Concurrent;

namespace DeveMediaManager.Services.PlexAccount;

/// <summary>Sign-ins at Plex that were just started. The token stays in here: the browser only gets the id of the sign-in.</summary>
public sealed class PlexSignIns(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30); // As long as Plex keeps the code.
    private readonly ConcurrentDictionary<Guid, SignIn> _signIns = [];

    public sealed class SignIn(PlexPin pin, DateTimeOffset startedAt)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public PlexPin Pin => pin;
        public DateTimeOffset StartedAt => startedAt;
        public string? Token { get; set; }
    }

    public SignIn Add(PlexPin pin)
    {
        foreach (var old in _signIns.Values.Where(IsOver)) _signIns.TryRemove(old.Id, out _);
        var signIn = new SignIn(pin, time.GetUtcNow());
        _signIns[signIn.Id] = signIn;
        return signIn;
    }

    public SignIn? Find(Guid id) => _signIns.TryGetValue(id, out var signIn) && !IsOver(signIn) ? signIn : null;

    private bool IsOver(SignIn signIn) => time.GetUtcNow() - signIn.StartedAt > Lifetime;
}
