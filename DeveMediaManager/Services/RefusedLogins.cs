using System.Collections.Concurrent;

namespace DeveMediaManager.Services;

/// <summary>
/// Remembers which passwords a service refused, so the app doesn't try them again by itself. Some services block an address
/// after a few failed logins. After a restart every password gets one new chance.
/// </summary>
public sealed class RefusedLogins
{
    private readonly ConcurrentDictionary<(string Url, string? Username, string? Password), string> _refused = [];

    /// <summary>Returns what was wrong, or null when this login wasn't refused before.</summary>
    public string? Find(ServiceEndpoint service) => _refused.GetValueOrDefault(Key(service));

    public void Add(ServiceEndpoint service, string message) => _refused[Key(service)] = message;

    public void Remove(ServiceEndpoint service) => _refused.TryRemove(Key(service), out _);

    private static (string, string?, string?) Key(ServiceEndpoint service) => (service.Url, service.Username, service.Password);
}
