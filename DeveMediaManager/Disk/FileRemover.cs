using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;

namespace DeveMediaManager.Disk;

/// <summary>
/// The only code that removes files or changes what they are linked to. It needs the log of an activity, so nothing
/// happens that the user can't see afterwards.
/// </summary>
public sealed class FileRemover(MediaDisk disk)
{
    private const string TemporaryEnding = ".dmm-link";

    /// <summary>
    /// Removes files, and the folders that are empty after that. It refuses as soon as one of them isn't what it was when
    /// it was found: then someone or something is still working on it.
    /// </summary>
    /// <param name="path">The file or folder that everything has to be in.</param>
    /// <returns>How much space came back.</returns>
    /// <exception cref="DiskException">With a message for the user, when it removed nothing.</exception>
    public async Task<long> RemoveAsync(string path, IReadOnlyList<FoundFile> files, IActivityLog log)
    {
        CheckPlace(path);
        var facts = new List<(FoundFile File, FileFacts Facts)>();
        foreach (var file in files)
        {
            if (!DiskScan.IsIn(file.Path, path)) throw new DiskException($"Nothing was removed: {file.Path} is not in {path}.");
            CheckPlace(file.Path);
            if (FileFacts.Read(file.Path) is not { } now) continue; // It is gone already.
            if (!IsSame(file, now)) throw new DiskException($"Nothing was removed: {Path.GetFileName(file.Path)} has changed since the last check. Check again and retry.");
            facts.Add((file, now));
        }

        var known = files.Select(file => file.Path).ToHashSet();
        if (Directory.Exists(path) && FindUnknown(path, known) is { } unknown) throw new DiskException($"Nothing was removed: {Path.GetFileName(unknown)} was added after the last check. Check again and retry.");

        long freed = 0;
        try
        {
            foreach (var file in facts.GroupBy(f => f.Facts.FileId))
            {
                foreach (var (name, _) in file)
                {
                    // The others took a moment to remove, and by now the folder can be a link to somewhere else.
                    CheckPlace(name.Path);
                    if (FileFacts.Read(name.Path) is not { } now || !IsSame(name, now)) throw new DiskException($"Stopped: {name.Path} changed while the files were being removed. This file and the remaining ones were not removed.");
                    Delete(name.Path);
                }

                var left = file.First().Facts.Links - file.Count();
                if (left <= 0) freed += file.First().Facts.SizeBytes;
                await log.InfoAsync(left <= 0 ? "Deleted" : $"Deleted, but no space was freed because the file has {Text.Count(left, "other hardlink")}", file.First().File.Path, file.First().Facts.SizeBytes);
            }

            if (Directory.Exists(path)) DeleteEmptyFolders(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DiskException(ex is UnauthorizedAccessException ? $"Unable to delete files in {Path.GetDirectoryName(path)}: permission denied. Make sure the folder is writable by the user running DeveMediaManager." : ex.Message, ex);
        }
        finally
        {
            if (freed > 0) await log.FreedAsync(freed);
            disk.Forget();
        }

        return freed;
    }

    private static bool IsSame(FoundFile file, FileFacts now) => now.FileId == file.FileId && now.SizeBytes == file.SizeBytes && now.ChangedAt == file.ChangedAt;

    /// <summary>
    /// Puts a hard link to one file in the place of another one. The link is made next to it and then takes its place in one
    /// step, so there is no moment at which the file isn't there.
    /// </summary>
    /// <exception cref="DiskException">When one of them isn't the file that was compared. Then nothing changed.</exception>
    public void ReplaceWithLink(FoundFile file, FoundFile original)
    {
        CheckPlace(file.Path);
        CheckPlace(original.Path);
        var temporary = Path.Combine(Path.GetDirectoryName(file.Path)!, $".{Guid.NewGuid():N}{TemporaryEnding}");
#pragma warning disable RS0030 // The activity log is with the caller, see the summary of this class.
        try
        {
            File.CreateHardLink(temporary, original.Path);
            // Once there is a link, it can't become another file anymore. So this is the moment to look what it is.
            if (FileFacts.Read(temporary) is not { } link || !IsSame(original, link) || FileFacts.Read(file.Path) is not { } now || !IsSame(file, now))
            {
                File.Delete(temporary);
                throw new DiskException($"Not linked: {Path.GetFileName(file.Path)} or its duplicate has changed since they were compared. Look for duplicates again.");
            }

            File.Move(temporary, file.Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            throw new DiskException(ex is UnauthorizedAccessException ? $"Unable to change files in {Path.GetDirectoryName(file.Path)}: permission denied. Make sure the folder is writable by the user running DeveMediaManager." : $"Unable to create a hardlink: {ex.Message}", ex);
        }
#pragma warning restore RS0030
        disk.Forget();
    }

    private static void Delete(string file)
    {
#pragma warning disable RS0030
        File.Delete(file);
#pragma warning restore RS0030
    }

    private void DeleteEmptyFolders(string folder)
    {
        CheckPlace(folder);
        foreach (var child in new DirectoryInfo(folder).EnumerateDirectories().Where(child => child.LinkTarget is null)) DeleteEmptyFolders(child.FullName);
#pragma warning disable RS0030
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
#pragma warning restore RS0030
    }

    private static string? FindUnknown(string folder, HashSet<string> known)
    {
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null || MediaDisk.IsIgnored(entry.Name)) continue;
            var unknown = entry is DirectoryInfo ? FindUnknown(entry.FullName, known) : known.Contains(entry.FullName) ? null : entry.FullName;
            if (unknown is not null) return unknown;
        }

        return null;
    }

    /// <summary>Only inside the media folder, and never through a symbolic link: that could lead anywhere.</summary>
    private void CheckPlace(string path)
    {
        if (Path.GetFullPath(path) != path || !DiskScan.IsIn(path, disk.Root) || path == disk.Root) throw new DiskException($"{path} is not in the media folder.");
        for (var folder = path; folder.Length > disk.Root.Length; folder = Path.GetDirectoryName(folder)!)
            if (new FileInfo(folder).LinkTarget is not null) throw new DiskException($"{folder} is a symbolic link to another folder, so DeveMediaManager won't change anything in it.");
    }
}
