using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Disk;

/// <summary>Finds the folders of the titles in the library on this disk.</summary>
public sealed class LibraryFolders(AppDbContext db, FolderSettings folders)
{
    public async Task<LibraryMap> FindAsync(DiskScan scan, CancellationToken ct)
    {
        // Also what is in a library that someone left out: its files are in use as well.
        var titles = await db.AllMediaItems.AsNoTracking().Where(m => m.Path != null).Select(m => new HiddenFolderFinder.Title(m.Id, m.ServiceConnectionId, m.ServiceConnection!.Name, m.ServiceConnection.Type, m.Kind, m.Title, m.Path!, m.OtherPaths, m.SizeBytes, m.Library, m.IsLeftOut)).ToListAsync(ct);
        var maps = new Dictionary<int, PathMap>();
        var all = new List<HiddenFolderFinder.Place>();
        foreach (var service in titles.GroupBy(title => title.ServiceConnectionId))
        {
            var map = await folders.FindAsync(service.Key, scan, service.Select(title => new PathMap.Sample(title.Path, title.IsFile && title.OtherPaths.Count == 0 ? title.SizeBytes : null)), ct);
            maps[service.Key] = map;
            all.AddRange(service.SelectMany(title => title.OtherPaths.Prepend(title.Path).Select(path =>
                new HiddenFolderFinder.Place(title, path, HiddenFolderFinder.FolderAbove(title.IsFile ? HiddenFolderFinder.FolderAbove(path) : path), map, (map.ToLocal(path) ?? map.ToSymbolicLink(path)) is { } local && local != scan.Root ? local : null))));
        }

        var found = all.Where(place => place.Here is not null).Select(place => new LibraryMap.Place(place.Title.Id, place.Title.Name, place.Here!)).ToList();
        var hidden = new HiddenFolderFinder(scan, all, maps.Values).Find();
        await folders.SetHiddenAsync(hidden);
        return new LibraryMap(maps, found, hidden);
    }
}

/// <param name="All">Every place where a title is. Two services can have a title in the same folder.</param>
/// <param name="Hidden">The folders of the library that can't be seen. What isn't seen to be in use, may be used there.</param>
public sealed class LibraryMap(IReadOnlyDictionary<int, PathMap> maps, IReadOnlyList<LibraryMap.Place> all, IReadOnlyList<HiddenFolder> hidden)
{
    /// <param name="Path">The folder of the title, or its only file.</param>
    public sealed record Place(int ItemId, string Title, string Path);

    private readonly Dictionary<string, Place> _places = all.DistinctBy(place => place.Path).ToDictionary(place => place.Path);
    private readonly HashSet<string> _above = all.SelectMany(place => Parents(place.Path)).ToHashSet();

    public IReadOnlyDictionary<int, PathMap> Maps => maps;
    public IReadOnlyList<Place> All => all;

    /// <summary>Why it isn't certain what the library uses. Null when all of it could be seen.</summary>
    public string? Problem { get; } = hidden.Count == 0 ? null : $"{Describe(hidden)} DeveMediaManager can't tell which downloads are still in use. Check Settings > Folders.";

    private static string Describe(IReadOnlyList<HiddenFolder> hidden)
    {
        if (hidden.All(folder => folder.Folder is null)) return $"Unable to find the files of {Text.Join(hidden.SelectMany(folder => folder.Services))} in the media folder.";
        if (hidden is not [var one])
        {
            var (count, examples) = ($"{Text.Number(hidden.Count)} folders of your library", string.Join(" and ", hidden.Select(folder => folder.Folder).OfType<string>().Take(2)));
            return hidden.Select(folder => folder.Because).Distinct().ToList() switch
            {
                [HiddenBecause.NotAllowed] => $"No permission to read {count}, such as {examples}.",
                [HiddenBecause.NotThere] => $"{count} don't exist in the media folder, such as {examples}.",
                [HiddenBecause.Empty] => $"{count} are empty inside the container, such as {examples}.",
                _ => $"Unable to see {count}, such as {examples}."
            };
        }

        var titles = one.Titles == 0 ? "" : $"{Text.Join(one.Services)} {(one.Services.Count == 1 ? "has" : "have")} {Text.Count(one.Titles, "title")} there";
        return one switch
        {
            { Because: HiddenBecause.NotAllowed } => $"No permission to read {one.Folder}{(titles.Length > 0 ? $", but {titles}" : "")}.",
            { Because: HiddenBecause.NotThere } => $"{one.Folder} does not exist in the media folder, but {titles}.",
            { Because: HiddenBecause.Empty } => $"{one.Folder} is empty inside the container, but {titles}.",
            _ => $"Unable to find the files of {Text.Join(one.Services)} in {one.Folder}."
        };
    }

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
