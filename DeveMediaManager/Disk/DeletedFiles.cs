namespace DeveMediaManager.Disk;

/// <summary>
/// Waits until a service has deleted files. It answers before it is done, and a torrent with a hundred files or a very large
/// one can take minutes on a busy disk.
/// </summary>
public static class DeletedFiles
{
    /// <summary>How long nothing may happen. As long as files keep disappearing, it is still working on it.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    /// <summary>Returns what is still there after that, with its size.</summary>
    public static async Task<IReadOnlyDictionary<string, long>> WaitAsync(IEnumerable<string> files, TimeProvider time, CancellationToken ct)
    {
        var left = Look(files);
        for (var last = time.GetTimestamp(); left.Count > 0 && time.GetElapsedTime(last) < Patience;)
        {
            await Task.Delay(250, ct);
            var now = Look(left.Keys);
            if (now.Count < left.Count) last = time.GetTimestamp();
            left = now;
        }

        return left;
    }

    /// <summary>Asks for everything about a file at once: it can disappear between two questions.</summary>
    private static Dictionary<string, long> Look(IEnumerable<string> files)
    {
        var found = new Dictionary<string, long>();
        foreach (var path in files)
        {
            try
            {
                if (FileFacts.Read(path) is { } facts) found[path] = facts.SizeBytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                found[path] = 0; // Not known, so it doesn't count as gone.
            }
        }

        return found;
    }
}
