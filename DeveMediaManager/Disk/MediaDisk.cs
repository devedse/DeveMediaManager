namespace DeveMediaManager.Disk;

/// <summary>A problem with the media folder, described for the user.</summary>
public sealed class DiskException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The folder with the library and the downloads. It is optional: without it the app knows what the services tell, but not
/// which files are linked to each other.
/// </summary>
public sealed class MediaDisk(IConfiguration configuration, TimeProvider time)
{
    /// <summary>One scan is good for everything that is checked right after each other.</summary>
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(5);

    /// <summary>For who only wants to know which folders there are.</summary>
    public static readonly TimeSpan OldestForFolders = TimeSpan.FromHours(6);

    /// <summary>For who wants to know whether something points to a file.</summary>
    public static readonly TimeSpan OldestForLinks = TimeSpan.FromMinutes(30);

    /// <summary>What the storage itself or a recycle bin puts in between. Nothing in there belongs to a title or a download.</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "@eaDir", "#recycle", "#snapshot", "@Recycle", "@Recently-Snapshot", "$RECYCLE.BIN", "System Volume Information", "lost+found", ".snapshots", ".zfs" };

    private readonly SemaphoreSlim _scanning = new(1);
    private volatile DiskScan? _last;
    private volatile bool _isOutdated;

    public string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuration["MediaDirectory"] ?? "/media"));

    /// <summary>Whether there is a folder with something in it. An image has an empty one of its own when nothing is mounted there.</summary>
    public bool IsThere
    {
        get
        {
            try
            {
                return Directory.Exists(Root) && Directory.EnumerateFileSystemEntries(Root).Any();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Whether something is mounted there. When that has nothing in it, this app started before the disk was there.</summary>
    public bool IsMounted => ReadMounts().Contains(Root);

    public (long Free, long Total) GetSpace()
    {
        try
        {
            var drive = new DriveInfo(Root);
            return (drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (0, 0);
        }
    }

    /// <summary>Whether the folder is mounted so that files can be changed. Writes nothing to find out.</summary>
    public bool CanWrite
    {
        get
        {
            if (!OperatingSystem.IsLinux()) return true;
            return FileFacts.CanWrite(Root) || Directory.EnumerateDirectories(Root).Any(FileFacts.CanWrite);
        }
    }

    public static bool IsIgnored(string name) => Ignored.Contains(name) || name.StartsWith(".Trash", StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes the next check look again, because something changed.</summary>
    public void Forget() => _isOutdated = true;

    /// <param name="oldest">
    /// How old it may be, also when something changed since. Looking again takes minutes on a big disk, and that would
    /// otherwise happen for every title or torrent in a long list. When it is left out, it has to be right.
    /// </param>
    /// <exception cref="DiskException">When there is no media folder.</exception>
    public async Task<DiskScan> ScanAsync(CancellationToken ct, TimeSpan? oldest = null)
    {
        await _scanning.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            if (_last is { } last && now >= last.At && (oldest is { } age ? now - last.At < age : !_isOutdated && now - last.At < KeepFor)) return last;
            if (!IsThere) throw new DiskException("The folder with your media isn't connected to this app, or it is empty.");
            _isOutdated = false; // Before the scan: what changes during it may be missing in it.
            return _last = await Task.Run(() => Scan(now, ct), ct);
        }
        finally
        {
            _scanning.Release();
        }
    }

    private DiskScan Scan(DateTime now, CancellationToken ct)
    {
        var files = new List<DiskFile>();
        var folders = new List<string>();
        var unreadable = new List<string>();
        var links = new List<SymbolicLink>();
        var mounts = ReadMounts();
        var waiting = new Stack<string>([Root]);
        while (waiting.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if (IsIgnored(entry.Name)) continue;
                    if (entry.LinkTarget is { } target)
                    {
                        // What it points to is found where it is. That something points to it is a reason to keep it.
                        links.Add(new SymbolicLink(entry.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(target, folder))));
                        continue;
                    }

                    if (entry is DirectoryInfo)
                    {
                        waiting.Push(entry.FullName);
                        folders.Add(entry.FullName);
                    }
                    else if (FileFacts.Read(entry.FullName) is { } facts)
                    {
                        files.Add(new DiskFile(entry.FullName, $"{facts.Disk} {mounts.FirstOrDefault(mount => DiskScan.IsIn(entry.FullName, mount))}", facts));
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (Directory.Exists(folder)) unreadable.Add(folder); // Otherwise it was removed in the meantime.
            }
        }

        return new DiskScan(now, Root, files, folders, unreadable, links);
    }

    /// <summary>
    /// The mounted folders, the deepest first. Two of them can be on the same disk, and still Linux refuses a hard link from
    /// one to the other.
    /// </summary>
    private static List<string> ReadMounts()
    {
        try
        {
            return File.ReadLines("/proc/self/mountinfo").Select(line => line.Split(' ')).Where(parts => parts.Length > 4)
                .Select(parts => parts[4].Replace(@"\040", " ").Replace(@"\011", "\t").Replace(@"\134", @"\")).Where(mount => mount != "/").Distinct().OrderByDescending(mount => mount.Length).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // Not on Linux.
        }
    }
}
