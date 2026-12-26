using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services;

/// <summary>Finds the configured services together with the code that talks to them.</summary>
public sealed class ServiceStore(AppDbContext db, SecretProtector secrets, IEnumerable<IServiceIntegration> integrations)
{
    public IServiceIntegration? FindIntegration(string type) => integrations.FirstOrDefault(i => i.Definition.Key == type);

    public ServiceEndpoint ToEndpoint(ServiceConnection connection) => new(connection.Id, connection.Type, connection.Name, connection.Url,
        secrets.Unprotect(connection.EncryptedApiKey), connection.Username, secrets.Unprotect(connection.EncryptedPassword));

    /// <summary>All configured services that can provide <typeparamref name="T"/>.</summary>
    public async Task<IReadOnlyList<(T Integration, ServiceEndpoint Service)>> GetAsync<T>(CancellationToken ct) where T : IServiceIntegration
    {
        var connections = await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);
        return connections.Select(c => (Integration: FindIntegration(c.Type), Connection: c)).Where(c => c.Integration is T)
            .Select(c => ((T)c.Integration!, ToEndpoint(c.Connection))).ToList();
    }
}
