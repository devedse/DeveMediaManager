using DeveMediaManager.Data;

namespace DeveMediaManager.Disk;

public enum HiddenBecause
{
    /// <summary>This app may not look in it.</summary>
    NotAllowed,

    /// <summary>It is known where it has to be, and there is no such folder.</summary>
    NotThere,

    /// <summary>Nothing of it was found, so it isn't known where it has to be either.</summary>
    NotFound,

    /// <summary>
    /// The folder is there, and no file is in it. When the other container has another disk or volume in this place, then this
    /// is what it looks like in all the others.
    /// </summary>
    Empty
}

/// <summary>A folder of the library that this app can't see. What is in there may still use a download.</summary>
/// <param name="Folder">The highest one of which nothing can be seen. Null when it is everything that the service has.</param>
/// <param name="Services">Who has titles there. Empty when it is next to the titles, and no service knows it.</param>
/// <param name="Libraries">In which libraries of the media server those are.</param>
public sealed record HiddenFolder(string? Folder, HiddenBecause Because, IReadOnlyList<string> Services, int Titles, IReadOnlyList<string> Libraries);

/// <summary>Finds out which folders of the library can't be seen, and why. That a single title is gone is no reason: that happens all the time.</summary>
/// <param name="all">Every place of every title, also of what is left out. Those are never a problem themselves.</param>
/// <param name="maps">Where the folders of each service are.</param>
internal sealed class HiddenFolderFinder(DiskScan scan, IReadOnlyList<HiddenFolderFinder.Place> all, IReadOnlyCollection<PathMap> maps)
{
    internal sealed record Title(int Id, int ServiceConnectionId, string Service, string Type, MediaKind Kind, string Name, string Path, List<string> OtherPaths, long SizeBytes, string? Library, bool IsLeftOut)
    {
        /// <summary>Of a movie that only the media server knows, the path is that of the file.</summary>
        public bool IsFile => Type == "plex" && Kind == MediaKind.Movie;
    }

    /// <param name="Above">The folder that the title has a folder in, together with others.</param>
    /// <param name="Here">Null when it isn't found.</param>
    internal sealed record Place(Title Title, string Path, string Above, PathMap Map, string? Here);

    /// <param name="Folder">Here, or what the service calls it when nothing of it is found.</param>
    private sealed record Lost(Place Place, string? Folder, HiddenBecause Because);

    /// <summary>The folders that have the folder of a title in them.</summary>
    private readonly HashSet<string> _withTitles = all.Where(place => place.Here is not null && scan.HasFolder(place.Here)).Select(place => Path.GetDirectoryName(place.Here)!).ToHashSet();

    public List<HiddenFolder> Find()
    {
        // A service can have its titles in more than one folder, for example on two disks, and one of those may not be here.
        // When others in the same folder are found, then the folder is here and only the title is gone.
        var missing = all.GroupBy(place => (place.Title.ServiceConnectionId, place.Above)).Where(folder => folder.All(place => place.Here is null)).SelectMany(folder => folder).Where(place => !place.Title.IsLeftOut);
        var lost = missing.GroupBy(place => (place.Title.ServiceConnectionId, FolderAbove(place.Path))).SelectMany(folder => folder.Select(place => Locate(place, folder.Count() == 1))).OfType<Lost>().ToList();
        var hidden = lost.Where(title => title.Because != HiddenBecause.NotFound).Concat(lost.Where(title => title.Because == HiddenBecause.NotFound).GroupBy(title => title.Place.Title.ServiceConnectionId).SelectMany(Simplify))
            .GroupBy(title => (title.Folder, title.Because, Service: title.Folder is null ? title.Place.Title.Service : null))
            .Select(folder => new HiddenFolder(folder.Key.Folder, folder.Key.Because, folder.Select(title => title.Place.Title.Service).Distinct().ToList(), folder.Select(title => title.Place.Title.Id).Distinct().Count(), folder.Select(title => title.Place.Title.Library).OfType<string>().Distinct().Order().ToList()))
            .OrderByDescending(folder => folder.Titles).ToList();
        hidden.AddRange(FindClosed().Where(folder => hidden.All(other => other.Folder != folder)).Select(folder => new HiddenFolder(folder, HiddenBecause.NotAllowed, [], 0, [])));
        return hidden;
    }

    /// <summary>Where a title has to be, and why it can't be seen there. Null when it can, and the title is just gone.</summary>
    /// <param name="isAlone">Whether no other title is missing from the same folder, so that can be a folder of its own.</param>
    private Lost? Locate(Place place, bool isAlone)
    {
        if (Expect(place) is not { } expected) return new(place, place.Above, HiddenBecause.NotFound);
        if (scan.Unreadable.FirstOrDefault(folder => DiskScan.IsIn(expected.Path, folder)) is { } closed) return new(place, closed, HiddenBecause.NotAllowed);

        var (missing, nearest) = (expected.Path, Path.GetDirectoryName(expected.Path)!);
        while (nearest != scan.Root && !scan.HasFolder(nearest)) (missing, nearest) = (nearest, Path.GetDirectoryName(nearest)!);
        // The media server can take a while to notice that something is gone. Then only the title itself is missing, between
        // others. An empty folder says nothing: that is also what is left of one when its disk isn't there.
        var isInPlace = missing == expected.Path;
        var isOwnFolder = place.Title.IsFile ? isAlone && missing == Path.GetDirectoryName(expected.Path) : isInPlace;
        if (expected.IsCertain && ((isOwnFolder && _withTitles.Contains(nearest)) || (isInPlace && place.Title.IsFile && scan.HasFilesIn(nearest)))) return null;
        if (isInPlace && nearest != scan.Root) missing = nearest;
        while (nearest != scan.Root && !scan.HasFilesIn(nearest)) (missing, nearest) = (nearest, Path.GetDirectoryName(nearest)!);
        return new(place, missing, scan.HasFolder(missing) ? HiddenBecause.Empty : HiddenBecause.NotThere);
    }

    /// <summary>
    /// When nothing of a service is found, the folders of the others tell more: most people give a folder the same name in all
    /// of their containers. That is good enough to explain something, but it isn't certain.
    /// </summary>
    private (string Path, bool IsCertain)? Expect(Place place)
    {
        if (place.Map.Expect(place.Path) is { } own) return own;
        if (maps.Select(map => map.Expect(place.Path)).FirstOrDefault(found => found?.IsCertain == true) is { } other) return (other.Path, false);
        return DiskScan.IsIn(place.Path, scan.Root) ? (place.Path, false) : null;
    }

    /// <summary>Of what isn't found at all only the name in the service is known, and that can be every folder in a folder.</summary>
    private IEnumerable<Lost> Simplify(IGrouping<int, Lost> service)
    {
        if (all.Count(place => place.Title.ServiceConnectionId == service.Key) == service.Count()) return service.Select(title => title with { Folder = null });
        var names = service.Select(title => title.Folder!).Distinct().ToList();
        var highest = names.ToDictionary(name => name, name => names.Where(other => name == other || (name.StartsWith(other, StringComparison.Ordinal) && name[other.Length] is ('/' or '\\'))).MinBy(other => other.Length));
        return service.Select(title => title with { Folder = highest[title.Folder!] });
    }

    /// <summary>
    /// The folders of the library that this app may not look in. There can be a symbolic link to anything in those. Also one
    /// that is next to the titles, because that is a title that no service knows.
    /// </summary>
    private IEnumerable<string> FindClosed()
    {
        if (scan.Unreadable.Count == 0) return [];
        var used = all.Where(place => place.Here is not null && !place.Title.IsLeftOut).Select(place => place.Here!).Distinct().ToList();
        // A movie of the media server is a file, mostly in a folder of its own. Then that folder is what is next to the others.
        var files = used.Where(place => !scan.HasFolder(place)).ToLookup(place => Path.GetDirectoryName(place)!);
        var withTitles = used.Select(place => Path.GetDirectoryName(place)!).SelectMany(folder => files[folder].Count() == 1 ? new[] { folder, Path.GetDirectoryName(folder)! } : [folder]).Where(folder => folder != scan.Root).ToHashSet();
        var leftOut = all.Where(place => place.Title.IsLeftOut).Select(place => Expect(place)?.Path).OfType<string>().ToList();
        return scan.Unreadable.Where(folder => used.Any(place => DiskScan.IsIn(place, folder) || DiskScan.IsIn(folder, place))
            || (withTitles.Contains(Path.GetDirectoryName(folder)!) && !leftOut.Any(place => DiskScan.IsIn(place, folder))));
    }

    /// <summary>For the path of a service, which can be one of Windows.</summary>
    internal static string FolderAbove(string path) => path[..Math.Max(0, path.TrimEnd('/', '\\').LastIndexOfAny(['/', '\\']))];
}
