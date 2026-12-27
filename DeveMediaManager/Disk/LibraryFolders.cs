using DeveMediaManager.Data;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Disk;

/// <summary>Finds the folders of the titles in the library on this disk.</summary>
public sealed class LibraryFolders(AppDbContext db, FolderSettings folders)
{
    public async Task<LibraryMap> FindAsync(DiskScan scan, CancellationToken ct)
    {
        var titles = await db.MediaItems.AsNoTracking().Where(m => m.Path != null).Select(m => new { m.Id, m.ServiceConnectionId, Service = m.ServiceConnection!.Name, m.ServiceConnection.Type, m.Kind, m.Title, m.Path, m.OtherPaths, m.SizeBytes }).ToListAsync(ct);
        var maps = new Dictionary<int, PathMap>();
        var places = new List<LibraryMap.Place>();
        var missing = new List<string>();
        foreach (var service in titles.GroupBy(t => (t.ServiceConnectionId, t.Service)))
        {
            // Of a movie that only the media server knows, the path is that of the file.
            var map = await folders.FindAsync(service.Key.ServiceConnectionId, scan, service.Select(t => new PathMap.Sample(t.Path!, t.Type == "plex" && t.Kind == MediaKind.Movie && t.OtherPaths.Count == 0 ? t.SizeBytes : null)), ct);
            maps[service.Key.ServiceConnectionId] = map;
            var paths = service.SelectMany(t => t.OtherPaths.Prepend(t.Path!).Select(path => (Title: t, Above: FolderAbove(t.Type == "plex" && t.Kind == MediaKind.Movie ? FolderAbove(path) : path), Here: (map.ToLocal(path) ?? map.ToSymbolicLink(path)) is { } local && local != scan.Root ? local : null))).ToList();
            places.AddRange(paths.Where(path => path.Here is not null).Select(path => new LibraryMap.Place(path.Title.Id, path.Title.Title, path.Here!)));
            // A service can have its titles in more than one folder, for example on two disks, and one of those may not be here.
            var lost = paths.GroupBy(path => path.Above).Where(folder => folder.All(path => path.Here is null)).Select(folder => folder.Key).Order().ToList();
            if (paths.All(path => path.Here is null)) missing.Add(service.Key.Service);
            else missing.AddRange(lost.Select(folder => $"{service.Key.Service} in {folder}"));
        }

        return new LibraryMap(maps, places, missing, scan);
    }

    private static string FolderAbove(string path) => path[..Math.Max(0, path.TrimEnd('/', '\\').LastIndexOfAny(['/', '\\']))];
}

/// <param name="All">Every place where a title is. Two services can have a title in the same folder.</param>
/// <param name="Missing">The services, or folders of them, of which not a single title was found. What isn't seen to be in use, may be used there.</param>
/// <param name="scan">For the folders that this app may not look in. Without it there are none.</param>
public sealed class LibraryMap(IReadOnlyDictionary<int, PathMap> maps, IReadOnlyList<LibraryMap.Place> all, IReadOnlyList<string> missing, DiskScan? scan = null)
{
    /// <param name="Path">The folder of the title, or its only file.</param>
    public sealed record Place(int ItemId, string Title, string Path);

    private readonly Dictionary<string, Place> _places = all.DistinctBy(place => place.Path).ToDictionary(place => place.Path);
    private readonly HashSet<string> _above = all.SelectMany(place => Parents(place.Path)).ToHashSet();

    public IReadOnlyDictionary<int, PathMap> Maps => maps;
    public IReadOnlyList<Place> All => all;

    /// <summary>
    /// Why it isn't certain what the library uses. Null when all of it could be seen. In a folder that this app may not look
    /// in, there can be a symbolic link to anything.
    /// </summary>
    public string? Problem =>
        missing.Count > 0 ? $"The files of {string.Join(" and ", missing)} can't be found in the media folder, so it isn't known whether those use it. See Settings, Folders."
        : scan?.Unreadable.FirstOrDefault(IsPartOfLibrary) is { } hidden ? $"This app may not look in {hidden}, so it isn't known whether something in there uses it. Check that the user of the container may read that folder."
        : null;

    /// <summary>Also a folder next to the titles, because that is a title that no service knows.</summary>
    private bool IsPartOfLibrary(string folder) => Touches(folder) || (Path.GetDirectoryName(folder) is { } above && above != scan?.Root && _above.Contains(above));

    /// <summary>The title that a file belongs to. Null when it is not in the folder of any.</summary>
    public Place? TitleAt(string path) => Parents(path).Prepend(path).Select(folder => _places.GetValueOrDefault(folder)).FirstOrDefault(place => place is not null);

    /// <summary>Whether something is a part of the library, or a folder with a part of the library in it.</summary>
    public bool Touches(string path) => _above.Contains(path) || TitleAt(path) is not null;

    /// <summary>
    /// The symbolic link that makes a file a part of the library, or that points to this very file. A link to a whole folder
    /// somewhere else is only a shortcut.
    /// </summary>
    public string? FindSymbolicLink(DiskScan scan, string path) => scan.SymbolicLinksTo(path).FirstOrDefault(link => link.IsDirect || Touches(link.Path)).Path;

    private static IEnumerable<string> Parents(string path)
    {
        for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder)) yield return folder;
    }
}
