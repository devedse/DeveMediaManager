using Microsoft.AspNetCore.DataProtection;

namespace DeveMediaManager.Infrastructure;

/// <summary>Encrypts the API keys and passwords in the database with a key that is stored next to it.</summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("ServiceCredentials");

    public string? Protect(string? secret) => string.IsNullOrEmpty(secret) ? null : _protector.Protect(secret);

    public string? Unprotect(string? encrypted) => string.IsNullOrEmpty(encrypted) ? null : _protector.Unprotect(encrypted);
}
