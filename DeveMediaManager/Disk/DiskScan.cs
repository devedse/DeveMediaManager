using DeveMediaManager.Data;

namespace DeveMediaManager.Disk;

/// <summary>A file that was found on the disk.</summary>
/// <param name="Volume">Hard links are only possible between files with the same value.</param>
public sealed record DiskFile(string Path, string Volume, FileFacts Facts)
{
    public long SizeBytes => Facts.SizeBytes;
    public string FileId => Facts.FileId;
    public int Links => Facts.Links;
    public string Name => System.IO.Path.GetFileName(Path);

    public FoundFile ToFound(string? usedAt = null) => new() { Path = Path, SizeBytes = SizeBytes, FileId = FileId, Links = Links, ChangedAt = Facts.ChangedAt, UsedAt = usedAt };
}

/// <summary>A symbolic link: not a file of its own, but it stops working when what it points to is gone.</summary>
/// <param name="Target">Where it points to. In another container that can be a place that isn't there in this one.</param>
public sealed record SymbolicLink(string Path, string Target);

/// <summary>Everything in the media folder at one moment.</summary>
public sealed class DiskScan
{
    private readonly List<DiskFile> _files; // Sorted by path, so everything in a folder is together.
    private readonly Dictionary<string, DiskFile> _byPath;
    private readonly ILookup<string, DiskFile> _byId;
    private readonly ILookup<string, DiskFile> _byName;
    private readonly HashSet<string> _folders;
    private readonly ILookup<string, string> _foldersByName;
    private readonly ILookup<string?, string> _foldersByParent;
    private readonly ILookup<string, SymbolicLink> _linksByTarget;
    private readonly ILookup<string, SymbolicLink> _linksByEnd;
    private readonly HashSet<string> _links;

    /// <param name="unreadable">The folders that this app may not look in.</param>
    public DiskScan(DateTime at, string root, IEnumerable<DiskFile> files, IEnumerable<string> folders, IReadOnlyList<string> unreadable, IReadOnlyList<SymbolicLink>? links = null)
    {
        At = at;
        Root = root;
        Unreadable = unreadable;
        _files = files.ToList();
        _files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        _byPath = _files.ToDictionary(file => file.Path);
        _byId = _files.ToLookup(file => file.FileId);
        _byName = _files.ToLookup(file => file.Name);
        _folders = folders.ToHashSet();
        _foldersByName = _folders.ToLookup(folder => Path.GetFileName(folder));
        _foldersByParent = _folders.ToLookup(folder => Path.GetDirectoryName(folder));
        _links = (links ?? []).Select(link => link.Path).ToHashSet();
        _linksByTarget = (links ?? []).ToLookup(link => link.Target);
        // The program that made the link can know the folder by another name, and then only the end of it is the same.
        _linksByEnd = (links ?? []).Where(link => !_byPath.ContainsKey(link.Target) && !_folders.Contains(link.Target)).ToLookup(link => EndOf(link.Target));
    }

    public DateTime At { get; }
    public string Root { get; }
    public IReadOnlyList<DiskFile> Files => _files;
    public IReadOnlyList<string> Unreadable { get; }

    public DiskFile? Find(string path) => _byPath.GetValueOrDefault(path);
    public bool HasFolder(string path) => _folders.Contains(path);
    public IEnumerable<string> FoldersNamed(string name) => _foldersByName[name];
    public IEnumerable<DiskFile> FilesNamed(string name) => _byName[name];

    /// <summary>Every name of a file, including the file itself.</summary>
    public IReadOnlyList<DiskFile> LinksOf(DiskFile file) => _byId[file.FileId].ToList();

    public bool IsSymbolicLink(string path) => _links.Contains(path);

    /// <summary>Whether it is a symbolic link, or in a folder that is one. A scan doesn't look behind those.</summary>
    public bool IsBehindSymbolicLink(string path)
    {
        for (var place = path; place.Length > Root.Length; place = Path.GetDirectoryName(place)!)
            if (_links.Contains(place)) return true;
        return false;
    }

    /// <summary>The symbolic links to a file, or to a folder that it is in. Those are not direct.</summary>
    public IEnumerable<(string Path, bool IsDirect)> SymbolicLinksTo(string path)
    {
        if (_links.Count == 0) yield break;
        for (var place = path; place.Length > Root.Length; place = Path.GetDirectoryName(place)!)
            foreach (var link in _linksByTarget[place].Concat(_linksByEnd[EndOf(place)])) yield return (link.Path, place == path);
    }

    private static string EndOf(string path) => $"{Path.GetFileName(Path.GetDirectoryName(path))}/{Path.GetFileName(path)}";

    public IEnumerable<string> FoldersIn(string folder) => _foldersByParent[folder];

    /// <summary>All files in a folder and in the folders below it. For a file, only that file.</summary>
    public IReadOnlyList<DiskFile> FilesIn(string path)
    {
        if (Find(path) is { } file) return [file];
        var prefix = path + Path.DirectorySeparatorChar;
        return _files.Skip(FirstFrom(prefix)).TakeWhile(found => found.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }

    public bool HasFilesIn(string folder) => FirstFrom(folder + Path.DirectorySeparatorChar) is var first && first < _files.Count && IsIn(_files[first].Path, folder);

    /// <summary>Where the first file is with a path that doesn't come before this.</summary>
    private int FirstFrom(string start)
    {
        var (from, to) = (0, _files.Count);
        while (from < to)
        {
            var middle = (from + to) / 2;
            if (string.CompareOrdinal(_files[middle].Path, start) < 0) from = middle + 1;
            else to = middle;
        }

        return from;
    }

    /// <summary>
    /// How much space comes back when these files are gone. A file only counts when all its names are in the list: with
    /// another one somewhere, even where this app can't see it, the space stays in use.
    /// </summary>
    public static long BytesFreedBy(IEnumerable<DiskFile> files) =>
        files.DistinctBy(file => file.Path).GroupBy(file => file.FileId).Where(names => names.Count() >= names.First().Links).Sum(names => names.First().SizeBytes);

    /// <summary>Whether a path is a folder, or something in it.</summary>
    public static bool IsIn(string path, string folder) => path == folder || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}
