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

    /// <summary>
    /// The disk as it is right now, for who is about to remove something. It looks in every folder, but only asks about the
    /// files that are new and the ones it is about, so it takes seconds where a scan can take minutes.
    /// </summary>
    /// <param name="closely">The files and folders it is about. These are looked at again completely, with every other name they have.</param>
    /// <exception cref="DiskException">When there is no media folder.</exception>
    public async Task<DiskScan> RefreshAsync(IEnumerable<string> closely, CancellationToken ct)
    {
        await _scanning.WaitAsync(ct);
        try
        {
            if (!IsThere) throw new DiskException("The folder with your media isn't connected to this app, or it is empty.");
            var now = time.GetUtcNow().UtcDateTime;
            var last = _last is { } scan && now >= scan.At && now - scan.At < OldestForFolders ? scan : null;
            if (last is null) _isOutdated = false;
            return _last = await Task.Run(() => last is not null && OperatingSystem.IsLinux() ? Refresh(last, closely.ToList(), ct) : Scan(now, ct), ct);
        }
        finally
        {
            _scanning.Release();
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private DiskScan Refresh(DiskScan last, List<string> closely, CancellationToken ct)
    {
        var (files, folders, unreadable, links, fresh) = (new Dictionary<string, DiskFile>(), new List<string>(), new List<string>(), new List<SymbolicLink>(), new HashSet<string>());
        var mounts = ReadMounts();
        void Look(string path)
        {
            if (!fresh.Add(path)) return;
            files.Remove(path);
            if (FileFacts.Read(path) is { } facts) files[path] = ToFile(path, facts, mounts);
        }

        var waiting = new Stack<string>([Root]);
        while (waiting.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var (name, kind) in FileFacts.ReadNames(folder))
                {
                    if (IsIgnored(name)) continue;
                    var path = Path.Combine(folder, name);
                    if (kind == EntryKind.Folder)
                    {
                        waiting.Push(path);
                        folders.Add(path);
                    }
                    else if (kind == EntryKind.Link && new FileInfo(path).LinkTarget is { } target) links.Add(ToLink(path, target));
                    else if (kind == EntryKind.File && last.Find(path) is { } known) files[path] = known;
                    else if (kind == EntryKind.File) Look(path);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                if (Directory.Exists(folder)) unreadable.Add(folder);
            }
        }

        void LookAgain(IEnumerable<string> paths)
        {
            foreach (var path in paths)
            {
                try
                {
                    Look(path);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    unreadable.Add(Path.GetDirectoryName(path)!);
                }
            }
        }

        LookAgain(closely.SelectMany(last.FilesIn).Select(file => file.Path).Concat(closely));
        // A name that came or went also changes how many names the others have.
        var touched = fresh.Select(files.GetValueOrDefault).OfType<DiskFile>().Concat(last.Files.Where(file => !files.ContainsKey(file.Path) || fresh.Contains(file.Path))).Select(file => file.FileId).ToHashSet();
        LookAgain(files.Values.Where(file => touched.Contains(file.FileId)).Select(file => file.Path).ToList());
        return new DiskScan(last.At, Root, files.Values, folders, unreadable, links);
    }

    private static DiskFile ToFile(string path, FileFacts facts, List<string> mounts) => new(path, $"{facts.Disk} {mounts.FirstOrDefault(mount => DiskScan.IsIn(path, mount))}", facts);

    /// <summary>What it points to is found where it is. That something points to it is a reason to keep it.</summary>
    private static SymbolicLink ToLink(string path, string target) => new(path, Path.TrimEndingDirectorySeparator(Path.GetFullPath(target, Path.GetDirectoryName(path)!)));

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
                        links.Add(ToLink(entry.FullName, target));
                        continue;
                    }

                    if (entry is DirectoryInfo)
                    {
                        waiting.Push(entry.FullName);
                        folders.Add(entry.FullName);
                    }
                    else if (FileFacts.Read(entry.FullName) is { } facts)
                    {
                        files.Add(ToFile(entry.FullName, facts, mounts));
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
