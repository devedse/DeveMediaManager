using System.Globalization;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;

namespace DeveMediaManager.Leftovers;

/// <summary>
/// Says what a leftover is, with only what was really found out: whether the library has the same files, what is in it, and
/// why nothing needs it. It is also what the activity says after it was removed, so it gives no advice.
/// </summary>
/// <param name="zone">For the dates in what it says.</param>
internal sealed class LeftoverText(LibraryMap library, DiskScan scan, TimeZoneInfo zone)
{
    /// <summary>What the library has of these files. Null when it uses none of them.</summary>
    public string? DescribeLibrary(IReadOnlyList<DiskFile> files)
    {
        var titles = files.Select(file => scan.LinksOf(file).Select(name => library.TitleAt(name.Path)?.Title).FirstOrDefault(title => title is not null)).OfType<string>().ToList();
        if (titles.Count == 0) return null;
        var names = titles.Distinct().ToList();
        var linked = $"{(names.Count <= 2 ? Text.Join(names) : $"{names[0]} and {names.Count - 1} other titles")} {(names.Count == 1 ? "is" : "are")} hardlinked to";
        if (titles.Count == files.Count) return $"Also in your library: {linked} {(files.Count == 1 ? "the same file, so this one takes" : "the same files, so these take")} up no extra space.";
        var others = files.Count - titles.Count;
        return $"Partly in your library: {linked} {titles.Count} of the {files.Count} files. Your library doesn't use the other {(others == 1 ? "one" : others)}.";
    }

    /// <summary>What is in it, when the library uses none of it.</summary>
    /// <param name="path">Where it is.</param>
    /// <param name="import">When Radarr or Sonarr did take it over once.</param>
    public string DescribeUnused(string path, bool isFolder, IReadOnlyList<DiskFile> files, ImportRecord? import = null)
    {
        if (files.Count == 0) return "This folder is empty.";
        var these = files.Count == 1 ? "this file" : "these files";
        var start = import is null ? $"Your library doesn't use {these}."
            : $"Imported on {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(import.ImportedAt, DateTimeKind.Utc), zone).ToString("d MMM yyyy", CultureInfo.InvariantCulture)}, but your library no longer uses {these}.";
        var outside = files.Count(file => file.Links > scan.LinksOf(file).Count);
        if (outside > 0) return $"{start} {(files.Count == 1 ? "It is" : outside == files.Count ? "They are" : $"{outside} of the {files.Count} {(outside == 1 ? "is" : "are")}")} also hardlinked outside the media folder.";
        if (DiskScan.BytesFreedBy(files) == 0 && files.SelectMany(scan.LinksOf).FirstOrDefault(file => !DiskScan.IsIn(file.Path, path)) is { } other)
            return $"{start} The same {(files.Count == 1 ? "file is" : "files are")} also in {Path.GetDirectoryName(other.Path)} (hardlinked), so {(files.Count == 1 ? "this one takes" : "these take")} up no extra space.";
        return isFolder ? $"{start} {DescribeContents(path, files)}" : start;
    }

    /// <summary>The kind of files says more than their number: whether it is a whole movie, or only what was around it.</summary>
    internal static string DescribeContents(string path, IReadOnlyList<DiskFile> files)
    {
        var videos = files.Where(file => TorrentJudge.IsMainVideo(Path.GetRelativePath(path, file.Path), file.SizeBytes)).ToList();
        if (videos.Count > 0) return $"Contains {Text.Count(videos.Count, "video")} ({SizeOf(videos)}).";
        var extras = files.Where(file => TorrentJudge.IsVideo(file.Name)).ToList();
        if (extras.Count > 0) return $"Contains only {(extras.Count == 1 ? "a sample or extra" : "samples or extras")} ({SizeOf(extras)}), not a movie or episode.";
        var archives = files.Where(file => IsArchive(file.Name)).ToList();
        if (archives.Count > 0) return $"Contains no video, but {Text.Count(archives.Count, "RAR file")} ({SizeOf(archives)}).";
        var most = files.GroupBy(file => Path.GetExtension(file.Name).ToLowerInvariant()).MaxBy(kind => kind.Sum(file => file.SizeBytes))!.Key;
        return $"Contains no video, only {Text.Count(files.Count, "other file")}{(most.Length == 0 ? "" : files.Count == 1 ? $" ({most})" : $" (mostly {most})")}.";
    }

    /// <summary>Why no torrent needs it.</summary>
    /// <param name="torrent">The torrent that has the folder it is in. Null when it is in no folder of a torrent.</param>
    /// <param name="wasTorrent">Whether it is known that there was one.</param>
    public string DescribeTorrent(string path, bool isFolder, IReadOnlyList<DiskFile> files, string client, string? torrent, bool wasTorrent)
    {
        if (torrent is null) return wasTorrent ? $"The torrent is no longer in {client}." : $"{client} has no torrent for this {(isFolder ? "folder" : "file")}.";
        var isUnpacked = files.Any(file => TorrentJudge.IsVideo(file.Name)) && Path.GetDirectoryName(path) is { } folder && scan.FilesIn(folder).Any(file => Path.GetDirectoryName(file.Path) == folder && IsArchive(file.Name));
        return $"In the folder of the torrent {torrent}, but not part of that torrent.{(isUnpacked ? $" {(files.Count == 1 ? "It was" : "They were")} probably unpacked from its RAR files." : "")}";
    }

    private static string SizeOf(IEnumerable<DiskFile> files) => Text.Size(files.Sum(file => file.SizeBytes));

    /// <summary>A .rar, and the parts after it: .r00 to .r99, and then .s00.</summary>
    private static bool IsArchive(string name) => Path.GetExtension(name).ToLowerInvariant() is ".rar" or ['.', >= 'r' and <= 'z', >= '0' and <= '9', >= '0' and <= '9'];
}
