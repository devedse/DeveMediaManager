namespace DeveMediaManager.Disk;

/// <summary>
/// Finds the files of a service on this disk. Every container calls the same folder something else, so /downloads/x in one
/// can be /media/torrents/x here. Which is which follows from the files themselves: the same name, size and folders.
/// </summary>
public sealed class PathMap
{
    private const int MostSamples = 2000;

    /// <param name="IsCertain">False when another folder fits nearly as well.</param>
    public sealed record Folder(string Service, string Here, int Matches, bool IsCertain);

    /// <summary>A file or folder of the service.</summary>
    /// <param name="SizeBytes">Helps to tell files with the same name apart. Folders have none.</param>
    /// <param name="OwnNames">How many names at the end belong to it, and so have to be the same here. A torrent with a folder has two or more.</param>
    public sealed record Sample(string Path, long? SizeBytes = null, int OwnNames = 1);

    private readonly DiskScan _scan;
    private readonly IReadOnlyList<Folder> _chosen;

    private PathMap(DiskScan scan, IReadOnlyList<Folder> chosen, IReadOnlyList<Folder> folders) => (_scan, _chosen, Folders) = (scan, chosen, folders);

    /// <summary>The folders of the service that were found, the one with the most files first.</summary>
    public IReadOnlyList<Folder> Folders { get; }

    /// <param name="chosen">What someone entered by hand. That always wins, also from what was found for a folder in it.</param>
    public static PathMap Find(DiskScan scan, IEnumerable<Sample> known, IReadOnlyList<Folder>? chosen = null)
    {
        var samples = known.ToList();
        // Spread over all of them, because the last ones can be in another folder.
        var step = samples.Count / MostSamples + 1;
        var fits = samples.Where((_, i) => i % step == 0).Select(sample => FindFits(scan, sample)).Where(found => found.Count > 0).ToList();
        var folders = new List<Folder>();
        while (fits.Count > 0)
        {
            var votes = fits.SelectMany(found => found).GroupBy(fit => fit).Select(group => (group.Key, Count: group.Count())).OrderByDescending(vote => vote.Count).ThenBy(vote => vote.Key.Here.Length).ToList();
            var (best, count) = votes[0];
            var isCertain = votes.All(vote => vote.Key == best || vote.Key.Service != best.Service || vote.Count * 2 <= count) && !folders.Any(other => IsElsewhere(scan, best, count, other));
            folders.Add(new Folder(best.Service, best.Here, count, isCertain));
            fits.RemoveAll(found => found.Contains(best));
        }

        return new PathMap(scan, chosen ?? [], [.. chosen ?? [], .. folders.Where(folder => chosen?.Any(own => IsIn(Split(folder.Service), own)) != true)]);
    }

    /// <summary>The file or folder here, or null when it isn't found.</summary>
    /// <param name="mustBeCertain">For when a wrong folder would do harm.</param>
    public string? ToLocal(string? path, bool mustBeCertain = false) =>
        FindPlaces(path, mustBeCertain).FirstOrDefault(local => _scan.Find(local) is not null || _scan.HasFolder(local) || local == _scan.Root);

    /// <summary>The same for what someone replaced by a symbolic link, or put in a folder that is one.</summary>
    public string? ToSymbolicLink(string? path) => FindPlaces(path, false).FirstOrDefault(_scan.IsBehindSymbolicLink);

    /// <summary>Where it has to be, going by what is known about the other files. Also when there is nothing in that place.</summary>
    /// <returns>Null when nothing is known about that folder.</returns>
    public (string Path, bool IsCertain)? Expect(string path) =>
        FindPlaces(path, true).FirstOrDefault() is { } certain ? (certain, true)
        : FindPlaces(path, false).FirstOrDefault() is { } other ? (other, false) : null;

    private IEnumerable<string> FindPlaces(string? path, bool mustBeCertain)
    {
        if (path is null) yield break;
        var parts = Split(path);
        // When it isn't where someone said that it is, then it isn't here. Another place would be a guess.
        var folders = _chosen.Where(folder => IsIn(parts, folder)).OrderByDescending(folder => Split(folder.Service).Length).Take(1).ToList();
        if (folders.Count == 0) folders = Folders.Where(folder => IsIn(parts, folder)).OrderByDescending(folder => Split(folder.Service).Length).ToList();
        foreach (var folder in folders)
            if (!mustBeCertain || folder.IsCertain) yield return Path.Combine([folder.Here, .. parts.Skip(Split(folder.Service).Length)]);
    }

    private static bool IsIn(string[] path, Folder folder) => Split(folder.Service) is var above && path.Length >= above.Length && path.Take(above.Length).SequenceEqual(above);

    /// <summary>
    /// Whether a folder was found in a place where, going by most of the other files, it isn't. Then someone moved or copied a
    /// few files out of it.
    /// </summary>
    private static bool IsElsewhere(DiskScan scan, (string Service, string Here) folder, int count, Folder other)
    {
        var (parts, above) = (Split(folder.Service), Split(other.Service));
        if (count * 2 > other.Matches || parts.Length <= above.Length || !parts.Take(above.Length).SequenceEqual(above)) return false;
        var expected = Path.Combine([other.Here, .. parts.Skip(above.Length)]);
        return expected != folder.Here && scan.HasFolder(expected) && scan.FilesIn(expected).Any();
    }

    /// <summary>What the folders above it would have to be, for the names that have the most in common with it.</summary>
    private static HashSet<(string Service, string Here)> FindFits(DiskScan scan, Sample sample)
    {
        var (parts, size) = (Split(sample.Path), sample.SizeBytes);
        if (parts.Length == 0) return [];
        var candidates = size is null ? scan.FoldersNamed(parts[^1]) : scan.FilesNamed(parts[^1]).Where(file => file.SizeBytes == size).Select(file => file.Path);
        var root = Split(scan.Root).Length;
        var fits = candidates.Select(candidate =>
        {
            var here = Split(candidate);
            var same = 0;
            while (same < parts.Length && same < here.Length - root && parts[^(same + 1)] == here[^(same + 1)]) same++;
            return (Same: same, Fit: (Service: "/" + string.Join('/', parts[..^same]), Here: Up(candidate, same)));
        }).Where(fit => fit.Same >= Math.Min(sample.OwnNames, parts.Length)).ToList();
        return fits.Count == 0 ? [] : fits.Where(fit => fit.Same == fits.Max(other => other.Same)).Select(fit => fit.Fit).ToHashSet();
    }

    private static string Up(string path, int levels)
    {
        for (var i = 0; i < levels; i++) path = Path.GetDirectoryName(path)!;
        return path;
    }

    private static string[] Split(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
}
