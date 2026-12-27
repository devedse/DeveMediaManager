using System.Security.Cryptography;
using System.Text.Json;

namespace DeveMediaManager.Infrastructure;

/// <summary>
/// A short text that stands for everything that someone saw of something. When it is another one by the time that it would
/// be removed, it is no longer what they agreed to.
/// </summary>
public static class Fingerprint
{
    public static string Of(params object?[] parts) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)))[..16];
}
