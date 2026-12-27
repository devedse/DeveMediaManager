using System.Security.Cryptography;

namespace DeveMediaManager.Disk;

/// <summary>
/// Tells files of the same size apart without reading all of them: a corrected version of a movie can be exactly as big as
/// the one before.
/// </summary>
public static class FilePieces
{
    private const int PieceSize = 256 * 1024;

    /// <summary>Something that is the same for two files when their start, middle and end are.</summary>
    /// <exception cref="IOException">When it can't be read.</exception>
    /// <exception cref="UnauthorizedAccessException">When this app may not read it.</exception>
    public static string Read(DiskFile file)
    {
        using var handle = File.OpenHandle(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[PieceSize];
        foreach (var start in new[] { 0, file.SizeBytes / 2, Math.Max(0, file.SizeBytes - PieceSize) })
        {
            var length = 0;
            while (length < buffer.Length && RandomAccess.Read(handle, buffer.AsSpan(length), start + length) is > 0 and var read) length += read;
            hash.AppendData(buffer, 0, length);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
