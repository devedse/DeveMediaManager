using System.Globalization;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;

namespace DeveMediaManager.Torrents;

/// <param name="Files">Every file that was downloaded, with where it is here. Null when it wasn't found.</param>
public sealed record SeenTorrent(int ConnectionId, DownloadEntry Entry, IReadOnlyList<(TorrentFile File, DiskFile? Here)> Files)
{
    /// <summary>Where the folders of its client are here. Null when the media folder isn't connected.</summary>
    public PathMap? Map { get; init; }

    /// <summary>False when its client didn't give the whole list of files.</summary>
    public bool IsComplete { get; init; } = true;

    /// <summary>Where its client has a file.</summary>
    public static string PathOf(DownloadEntry entry, TorrentFile file) => $"{entry.SavePath?.TrimEnd('/', '\\')}/{file.Path}";
}

/// <summary>
/// Decides what a torrent is still good for, and whether the rule of its tracker lets it go. When something isn't known,
/// it says so and nothing happens: a torrent that stays too long costs space, but one that went too soon is lost.
/// </summary>
/// <param name="Scan">Null when the media folder isn't connected.</param>
/// <param name="Library">Null as well then.</param>
/// <param name="zone">For the dates in what it says.</param>
public sealed class TorrentJudge(DiskScan? scan, LibraryMap? library, ImportHistory.State imports, IReadOnlyCollection<SeenTorrent> all, IReadOnlyDictionary<string, TrackerRule> rules, long partlyUsedBytes, DateTime now, TimeZoneInfo zone)
{
    /// <summary>Radarr and Sonarr look every minute, but someone may also import by hand.</summary>
    private static readonly TimeSpan TimeToImport = TimeSpan.FromDays(1);
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".m4v", ".ts", ".m2ts", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".iso", ".vob", ".flv" };

    /// <summary>What Plex and most people call the folders for what comes with a movie.</summary>
    private static readonly HashSet<string> Extras = new(StringComparer.OrdinalIgnoreCase)
        { "extras", "extra", "featurettes", "featurette", "behind the scenes", "deleted scenes", "interviews", "scenes", "shorts", "trailers", "trailer", "other", "bonus", "bonus features", "sample", "samples", "proof" };

    /// <summary>The videos in the library per size, to recognize a copy. Another version can be exactly as big, so the size alone says nothing.</summary>
    private readonly Lazy<ILookup<long, DiskFile>> _library = new(() => (library?.All ?? []).SelectMany(place => scan!.FilesIn(place.Path)).Where(file => IsVideo(file.Path)).ToLookup(file => file.SizeBytes));

    /// <summary>How many torrents have a file under this name. Two torrents can share one download.</summary>
    private readonly Dictionary<string, int> _owners = all.SelectMany(torrent => torrent.Files.Select(file => file.Here?.Path).OfType<string>().Distinct()).GroupBy(path => path).ToDictionary(group => group.Key, group => group.Count());

    /// <summary>The same in the words of the client itself, for files that aren't found here.</summary>
    private readonly Dictionary<(int, string), int> _names = all.SelectMany(torrent => torrent.Files.Select(file => (torrent.ConnectionId, SeenTorrent.PathOf(torrent.Entry, file.File))).Distinct()).GroupBy(name => name).ToDictionary(group => group.Key, group => group.Count());

    /// <summary>To recognize the same file in two clients when it isn't known where one of them has it. Small ones can be the same by chance.</summary>
    private readonly ILookup<(string, long), (int ConnectionId, bool IsFound)> _everywhere = all.SelectMany(torrent => torrent.Files.Where(file => file.File.SizeBytes >= 1 << 20).Select(file => (Key: (Path.GetFileName(file.File.Path), file.File.SizeBytes), torrent.ConnectionId, IsFound: file.Here is not null))).ToLookup(file => file.Key, file => (file.ConnectionId, file.IsFound));

    private sealed record Verdict(TorrentUse Use, string Explanation, long UnusedBytes = 0, long FreesBytes = 0, int? ItemId = null, bool IsRemovable = false, bool MayBeOnlyCopy = false);

    /// <summary>For a file with more names than this app can find.</summary>
    public const string Elsewhere = "a hardlink outside the media folder";

    private const string SharedNote = " Another torrent uses the same files, so removing this one doesn't delete them.";

    public static bool IsVideo(string path) => Videos.Contains(Path.GetExtension(path));

    /// <summary>
    /// What someone saw of a torrent when they chose it, or what a rule found. Not how many links its files have: that also
    /// changes when another torrent with the same files goes, and what those links are for is a part of what it is used for.
    /// </summary>
    public static string SeenOf(TorrentRecord torrent) =>
        Fingerprint.Of(torrent.Name, torrent.SizeBytes, torrent.Use, torrent.MayBeOnlyCopy, torrent.Files.OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => new object?[] { file.Path, file.SizeBytes, file.FileId, file.UsedAt is null }));

    public TorrentRecord Judge(SeenTorrent torrent)
    {
        var entry = torrent.Entry;
        var uses = torrent.Files.Select(file => (file.File, file.Here, UsedAt: file.Here is null ? null : FindUse(file.Here))).ToList();
        var verdict = Decide(torrent, uses);
        var rule = entry.Source is null ? null : rules.GetValueOrDefault(entry.Source);
        var (canGo, canGoAt, about) = verdict.Use switch
        {
            TorrentUse.NoLongerNeeded => Apply(rule, entry),
            TorrentUse.PartlyInUse when !verdict.IsRemovable => (false, null, ""),
            TorrentUse.PartlyInUse when verdict.FreesBytes < partlyUsedBytes => (false, null, $" Removing it would free up less than {Text.Size(partlyUsedBytes)}, so it isn't removed automatically."),
            TorrentUse.PartlyInUse => Apply(rule, entry),
            _ => (false, (DateTime?)null, "")
        };
        if (IsShared(torrent) && verdict.Use is (TorrentUse.NoLongerNeeded or TorrentUse.PartlyInUse or TorrentUse.NeverImported)) about = SharedNote + about;
        return new TorrentRecord
        {
            ServiceConnectionId = torrent.ConnectionId, Hash = entry.ExternalId, Name = entry.Name, Tracker = entry.Source, Category = entry.Category, SizeBytes = entry.SizeBytes, Use = verdict.Use,
            UnusedBytes = verdict.UnusedBytes, FreesBytes = verdict.FreesBytes, CanGo = canGo, CanGoAt = canGoAt, Explanation = verdict.Explanation + about, SharesFiles = IsShared(torrent),
            AddedAt = entry.AddedAt, FinishedAt = entry.FinishedAt, IsStopped = entry.State is DownloadState.Finished or DownloadState.Paused, SeedingSeconds = entry.SeedingSeconds ?? 0, Ratio = entry.Ratio,
            MediaItemId = verdict.ItemId, CheckedAt = now, MayBeOnlyCopy = verdict.MayBeOnlyCopy,
            Files = uses.Select(file => file.Here?.ToFound(file.UsedAt) is { } found ? found : new FoundFile { Path = file.File.Path, SizeBytes = file.File.SizeBytes }).ToList()
        };
    }

    private Verdict Decide(SeenTorrent torrent, List<(TorrentFile File, DiskFile? Here, string? UsedAt)> files)
    {
        var entry = torrent.Entry;
        if (!torrent.IsComplete) return new(TorrentUse.Unknown, "The download client returned an incomplete file list, so DeveMediaManager can't tell what else is in this torrent.");
        if (entry.State == DownloadState.Failed) return new(TorrentUse.Unknown, "The download client reports an error or missing files for this torrent.");
        if (entry.Percent < 100) return new(TorrentUse.Downloading, "Still downloading.");
        if (scan is null || library is null) return new(TorrentUse.Unknown, "The media folder isn't mounted, so DeveMediaManager can't check whether these files are in use.");

        var wanted = files.Where(file => file.File.IsWanted).ToList();
        var main = wanted.Where(file => IsVideo(file.File.Path) && !IsSample(file.File)).ToList();
        if (main.Count == 0) main = wanted;
        if (main.Count == 0 || main.Any(file => file.Here is null)) return new(TorrentUse.Unknown, "Its files were not found in the media folder, or were found in more than one place. Check Settings > Folders.");

        var used = main.Where(file => file.UsedAt is not null).ToList();
        var unused = wanted.Where(file => file.UsedAt is null).Sum(file => file.File.SizeBytes);
        var place = used.Select(file => library.TitleAt(file.UsedAt!)).FirstOrDefault(title => title is not null);
        // What Radarr or Sonarr never took over may be the only copy, also when they did take the rest.
        var never = main.Where(file => file.UsedAt is null && IsVideo(file.File.Path) && !IsExtra(file.File) && !WasImported(torrent, file.File)).Select(file => Path.GetFileName(file.File.Path)).ToList();
        if (used.Count > 0)
        {
            var title = place?.Title ?? used[0].UsedAt!;
            // Without a second name for the files in use, removing the torrent would take them from the library.
            var isOwnCopy = used.All(file => !IsDirect(file.Here!, file.UsedAt!));
            var describeUsed = $"{Text.Number(used.Count)} of {Text.Count(main.Count, "file")} {(used.Count == 1 ? "is" : "are")} still in use by {title}.";
            if (used.Count == main.Count) return new(TorrentUse.InUse, isOwnCopy ? $"In use by {title}." : $"In use by {title}, directly from the torrent's folder (not hardlinked).", unused, 0, place?.ItemId);
            if (library.Problem is not null) return new(TorrentUse.Unknown, library.Problem, unused);
            if (imports.Problem is not null) return new(TorrentUse.Unknown, $"Partly in use by {title}. Unable to check whether the rest still has to be imported. {imports.Problem}", unused, 0, place?.ItemId);
            if (imports.Queue[entry.DownloadId ?? ""].Any()) return new(TorrentUse.WaitingForImport, $"Partly in use by {title}. The rest is waiting to be imported.", unused, 0, place?.ItemId);
            if (never.Count > 0) return new(TorrentUse.PartlyInUse, $"{describeUsed} {Name(never)} never imported, so this may be your only copy.", unused, Freed(torrent), place?.ItemId, MayBeOnlyCopy: true);
            return new(TorrentUse.PartlyInUse, $"{describeUsed}{(isOwnCopy ? "" : " Your library uses them directly from the torrent's folder (not hardlinked), so the torrent can't be removed.")}", unused, Freed(torrent), place?.ItemId, isOwnCopy);
        }

        if (library.Problem is not null) return new(TorrentUse.Unknown, library.Problem, unused);
        if (imports.Problem is not null) return new(TorrentUse.Unknown, $"Not in use by your library. Unable to check whether it still has to be imported. {imports.Problem}", unused, Freed(torrent));
        var waiting = imports.Queue[entry.DownloadId ?? ""].Select(queued => queued.Entry).ToList();
        if (waiting.Count > 0) return new(TorrentUse.WaitingForImport, waiting.Select(queued => queued.Problem).FirstOrDefault(problem => problem is not null) is { } problem ? $"Unable to import automatically: {problem}" : "Waiting to be imported.", unused, Freed(torrent));
        if (imports.Imports[entry.DownloadId ?? ""].Any())
        {
            if (never.Count > 0) return new(TorrentUse.NeverImported, $"Only partly imported. {Name(never)} never imported, so this may be your only copy.", unused, Freed(torrent), MayBeOnlyCopy: true);
            var copies = main.Select(file => FindCopy(file.Here!)).ToList();
            return new(TorrentUse.NoLongerNeeded, copies.All(copy => copy is not null) ? $"{library.TitleAt(copies[0]!.Path)?.Title ?? "Your library"} has its own copy of these files, so this torrent is no longer needed."
                : DescribeReplacement(entry) ?? "It was imported, but your library no longer uses these files.", unused, Freed(torrent));
        }

        return entry.FinishedAt is { } finished && now - finished < TimeToImport
            ? new(TorrentUse.WaitingForImport, "Finished less than a day ago, so it may still be imported.", unused, Freed(torrent))
            : new(TorrentUse.NeverImported, "No import found in the history of Radarr or Sonarr, so this may be your only copy.", unused, Freed(torrent), MayBeOnlyCopy: true);

        static string Name(List<string> files) => files.Count == 1 ? $"{files[0]} was" : $"{Text.Number(files.Count)} files (such as {files[0]}) were";
    }

    /// <summary>A file in the library with the same contents. Null as well when that can't be seen.</summary>
    private DiskFile? FindCopy(DiskFile file)
    {
        var others = _library.Value[file.SizeBytes].Where(other => other.FileId != file.FileId).ToList();
        return others.Count > 0 && ReadPieces(file) is { } pieces ? others.FirstOrDefault(other => ReadPieces(other) == pieces) : null;

        static string? ReadPieces(DiskFile file)
        {
            try
            {
                return FilePieces.Read(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>What Radarr or Sonarr took over later in its place. Null when that isn't known for all of it.</summary>
    private string? DescribeReplacement(DownloadEntry entry)
    {
        var newest = imports.Imports[entry.DownloadId ?? ""].Select(record => imports.Newest.GetValueOrDefault(record.Id)).ToList();
        if (newest.Any(record => record?.SourceTitle is null)) return null;
        var last = newest.MaxBy(record => record!.ImportedAt)!;
        var on = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(last.ImportedAt, DateTimeKind.Utc), zone).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        return newest.All(record => record!.SourceTitle == last.SourceTitle)
            ? $"Replaced by {last.SourceTitle} on {on}. Your library no longer uses these files."
            : $"Replaced by other downloads, most recently by {last.SourceTitle} on {on}. Your library no longer uses these files.";
    }

    /// <summary>Whether something uses the very file of the torrent, and has no name of its own for it.</summary>
    private bool IsDirect(DiskFile file, string usedAt) => usedAt == file.Path || scan!.IsSymbolicLink(usedAt);

    /// <summary>What else uses a file: another name for it that isn't a part of any torrent, or the library itself.</summary>
    private string? FindUse(DiskFile file)
    {
        var names = scan!.LinksOf(file);
        var others = names.Where(name => name.Path != file.Path && !_owners.ContainsKey(name.Path)).Select(name => name.Path).ToList();
        return others.FirstOrDefault(name => library!.TitleAt(name) is not null)
            ?? (library!.TitleAt(file.Path) is not null ? file.Path : null)
            ?? others.FirstOrDefault()
            ?? names.Select(name => library!.FindSymbolicLink(scan!, name.Path)).FirstOrDefault(link => link is not null)
            // It has a name in a place this app can't see. What that is for isn't known, so it counts as used.
            ?? (file.Links > names.Count ? Elsewhere : null);
    }

    /// <summary>
    /// Whether another torrent has one of its files, in any client. When that isn't certain it counts as well, because then
    /// the files only stay.
    /// </summary>
    private bool IsShared(SeenTorrent torrent) =>
        torrent.Files.Any(file => (file.Here is not null && _owners.GetValueOrDefault(file.Here.Path) > 1)
            || _names[(torrent.ConnectionId, SeenTorrent.PathOf(torrent.Entry, file.File))] > 1
            || _everywhere[(Path.GetFileName(file.File.Path), file.File.SizeBytes)].Any(other => other.ConnectionId != torrent.ConnectionId && (file.Here is null || !other.IsFound)))
        || all.Any(other => !other.IsComplete && other != torrent && IsNear(other.Entry, torrent.Entry));

    /// <summary>Most torrents have a folder of their own, and then only one in the same folder can have the same files.</summary>
    private static bool IsNear(DownloadEntry other, DownloadEntry torrent) =>
        other.Folder is null || torrent.Folder is null || other.Name == torrent.Name || TorrentFileCache.IsSameOrIn(other.Folder, torrent.Folder) || TorrentFileCache.IsSameOrIn(torrent.Folder, other.Folder);

    /// <summary>
    /// Whether Radarr or Sonarr took over this very file. The name is enough when the torrent has it once. Otherwise the
    /// folders have to be the same as well, because the other one can be something else.
    /// </summary>
    private bool WasImported(SeenTorrent torrent, TorrentFile file)
    {
        var name = Path.GetFileName(file.Path);
        var isOnlyOne = torrent.Files.Count(other => Path.GetFileName(other.File.Path).Equals(name, StringComparison.OrdinalIgnoreCase)) == 1;
        return imports.Imports[torrent.Entry.DownloadId ?? ""].Any(record => isOnlyOne ? name.Equals(record.FileName, StringComparison.OrdinalIgnoreCase) : record.FilePath?.Replace('\\', '/').EndsWith($"/{file.Path}", StringComparison.Ordinal) == true);
    }

    private long Freed(SeenTorrent torrent) => IsShared(torrent) ? 0 : DiskScan.BytesFreedBy(torrent.Files.Select(file => file.Here).OfType<DiskFile>());

    /// <summary>Whether a file is a movie or an episode, and not something that comes with one.</summary>
    public static bool IsMainVideo(string path, long sizeBytes) => new TorrentFile(path.Replace('\\', '/'), sizeBytes, true) is var file && IsVideo(path) && !IsSample(file) && !IsExtra(file);

    private static bool IsSample(TorrentFile file) => Path.GetFileNameWithoutExtension(file.Path).Contains("sample", StringComparison.OrdinalIgnoreCase) && file.SizeBytes < 300L << 20;

    private static bool IsExtra(TorrentFile file) => file.Path.Split('/').SkipLast(1).Any(Extras.Contains) || Path.GetFileNameWithoutExtension(file.Path).EndsWith("-trailer", StringComparison.OrdinalIgnoreCase);

    private (bool CanGo, DateTime? At, string About) Apply(TrackerRule? rule, DownloadEntry entry)
    {
        if (entry.Source is null) return (false, null, " It has no tracker, so no rule applies to it.");
        if (rule is null) return (false, null, $" There is no rule for {entry.Source}, so it isn't removed automatically.");
        var seeded = (entry.SeedingSeconds ?? 0) / 86_400.0;
        // Rounded down, so it never looks as if it got to what the tracker asks for while it didn't.
        var past = $"Seeded for {Text.Days(Math.Floor(seeded * 10) / 10)}{(entry.Ratio is { } done ? $" with a ratio of {Math.Floor(done * 100 + 1e-6) / 100:0.##}" : "")}";
        if (seeded >= rule.MinimumDays || (rule.MinimumRatio is { } ratio && entry.Ratio >= ratio)) return (true, null, $" {past}. {Describe(rule)}, so it can be removed.");
        var isSeeding = entry.State == DownloadState.Seeding;
        return (false, isSeeding ? now.AddDays(rule.MinimumDays - seeded) : null, $" {past}. {Describe(rule)}, so it can't be removed yet.{(isSeeding ? "" : " The torrent is stopped, so its seeding time doesn't go up.")}");
    }

    public static string Describe(TrackerRule rule) =>
        rule.MinimumDays <= 0 ? $"Your rule for {rule.Tracker} has no minimum seeding time" : $"Your rule for {rule.Tracker} requires {Text.Days(rule.MinimumDays)} of seeding{(rule.MinimumRatio is { } ratio ? $" or a ratio of {ratio:0.##}" : "")}";
}
