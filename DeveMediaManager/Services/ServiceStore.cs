using System.Security.Cryptography;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Services;

/// <summary>A configured service together with the code that talks to it.</summary>
public record ConfiguredService<T>(T Integration, ServiceConnection Connection);

/// <summary>Finds the configured services together with the code that talks to them.</summary>
public sealed class ServiceStore(AppDbContext db, SecretProtector secrets, IEnumerable<IServiceIntegration> integrations)
{
    public IServiceIntegration? FindIntegration(string type) => integrations.FirstOrDefault(i => i.Definition.Key == type);

    /// <exception cref="ServiceException">When the stored key can't be decrypted.</exception>
    public ServiceEndpoint ToEndpoint(ServiceConnection connection)
    {
        try
        {
            return new(connection.Id, connection.Type, connection.Name, connection.Url, secrets.Unprotect(connection.EncryptedApiKey), connection.Username, secrets.Unprotect(connection.EncryptedPassword),
                connection.AcceptAnyCertificate, connection.ServerId);
        }
        catch (CryptographicException ex)
        {
            throw new ServiceException(ServiceProblem.Refused, $"The stored key of {connection.Name} can't be read anymore, because the \"keys\" folder of this app was removed or replaced. Enter the key again.", ex);
        }
    }

    /// <summary>All configured services that can provide <typeparamref name="T"/>.</summary>
    public async Task<IReadOnlyList<ConfiguredService<T>>> GetAsync<T>(CancellationToken ct) where T : IServiceIntegration
    {
        var connections = await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);
        return connections.Where(c => FindIntegration(c.Type) is T).Select(c => new ConfiguredService<T>((T)FindIntegration(c.Type)!, c)).ToList();
    }
}
