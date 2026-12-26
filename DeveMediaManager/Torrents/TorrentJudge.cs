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
}

/// <summary>
/// Decides what a torrent is still good for, and whether the rule of its tracker lets it go. When something isn't known,
/// it says so and nothing happens: a torrent that stays too long costs space, but one that went too soon is lost.
/// </summary>
/// <param name="Scan">Null when the media folder isn't connected.</param>
/// <param name="Library">Null as well then.</param>
public sealed class TorrentJudge(DiskScan? scan, LibraryMap? library, ImportHistory.State imports, IReadOnlyCollection<SeenTorrent> all, IReadOnlyDictionary<string, TrackerRule> rules, long partlyUsedBytes, DateTime now)
{
    /// <summary>Radarr and Sonarr look every minute, but someone may also import by hand.</summary>
    private static readonly TimeSpan TimeToImport = TimeSpan.FromDays(1);
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".m4v", ".ts", ".m2ts", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".iso", ".vob", ".flv" };

    /// <summary>What Plex and most people call the folders for what comes with a movie.</summary>
    private static readonly HashSet<string> Extras = new(StringComparer.OrdinalIgnoreCase)
        { "extras", "extra", "featurettes", "featurette", "behind the scenes", "deleted scenes", "interviews", "scenes", "shorts", "trailers", "trailer", "other", "bonus", "bonus features", "sample", "samples", "proof" };

    /// <summary>The videos in the library per size, to recognize a copy. Two different ones never have exactly the same size.</summary>
    private readonly Lazy<ILookup<long, DiskFile>> _library = new(() => (library?.All ?? []).SelectMany(place => scan!.FilesIn(place.Path)).Where(file => IsVideo(file.Path)).ToLookup(file => file.SizeBytes));

    /// <summary>How many torrents have a file under this name. Two torrents can share one download.</summary>
    private readonly Dictionary<string, int> _owners = all.SelectMany(torrent => torrent.Files.Select(file => file.Here?.Path).OfType<string>().Distinct()).GroupBy(path => path).ToDictionary(group => group.Key, group => group.Count());

    private sealed record Verdict(TorrentUse Use, string Explanation, long UnusedBytes = 0, long FreesBytes = 0, int? ItemId = null, bool IsRemovable = false, bool MayBeOnlyCopy = false);

    public const string SharedNote = " Another torrent has the same files, so they stay as long as that one is there.";

    public static bool IsVideo(string path) => Videos.Contains(Path.GetExtension(path));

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
            TorrentUse.PartlyInUse when verdict.FreesBytes < partlyUsedBytes => (false, null, $" It stays, because less than {Text.Size(partlyUsedBytes)} would come back."),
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
        if (entry.State == DownloadState.Failed) return new(TorrentUse.Unknown, "The download client says that it has an error, or that files are missing.");
        if (entry.Percent < 100) return new(TorrentUse.Downloading, "It isn't finished yet.");
        if (scan is null || library is null) return new(TorrentUse.Unknown, "The media folder isn't connected to this app, so it can't see what uses the files.");

        var wanted = files.Where(file => file.File.IsWanted).ToList();
        var main = wanted.Where(file => IsVideo(file.File.Path) && !IsSample(file.File)).ToList();
        if (main.Count == 0) main = wanted;
        if (main.Count == 0 || main.Any(file => file.Here is null)) return new(TorrentUse.Unknown, "Its files can't be found in the media folder, or in more than one place. See Settings, Folders.");

        var used = main.Where(file => file.UsedAt is not null).ToList();
        var unused = wanted.Where(file => file.UsedAt is null).Sum(file => file.File.SizeBytes);
        var place = used.Select(file => library.TitleAt(file.UsedAt!)).FirstOrDefault(title => title is not null);
        // What Radarr or Sonarr never took over may be the only copy, also when they did take the rest.
        var imported = imports.Imports[entry.DownloadId ?? ""].Select(record => record.FileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var never = main.Where(file => file.UsedAt is null && IsVideo(file.File.Path) && !IsExtra(file.File) && !imported.Contains(Path.GetFileName(file.File.Path))).Select(file => Path.GetFileName(file.File.Path)).ToList();
        if (used.Count > 0)
        {
            var title = place?.Title ?? used[0].UsedAt!;
            // Without a second name for the files in use, removing the torrent would take them from the library.
            var isOwnCopy = used.All(file => !IsDirect(file.Here!, file.UsedAt!));
            if (used.Count == main.Count) return new(TorrentUse.InUse, isOwnCopy ? $"{title} uses it." : $"{title} uses it, straight from the folder of the torrent.", unused, 0, place?.ItemId);
            if (library.Missing.Count > 0) return Unseen(unused);
            if (imports.Queue[entry.DownloadId ?? ""].Any()) return new(TorrentUse.WaitingForImport, $"{title} uses a part of it, and the rest still has to be imported.", unused, 0, place?.ItemId);
            if (never.Count > 0) return new(TorrentUse.PartlyInUse, $"{title} still uses {Text.Number(used.Count)} of the {Text.Count(main.Count, "file")}. As far as is known {Name(never)} never in your library, so this may be the only copy, and it stays.", unused, Freed(torrent), place?.ItemId, MayBeOnlyCopy: true);
            return new(TorrentUse.PartlyInUse, $"{title} still uses {Text.Number(used.Count)} of the {Text.Count(main.Count, "file")}.{(isOwnCopy ? "" : " It stays, because the library uses the files straight from the folder of the torrent.")}", unused, Freed(torrent), place?.ItemId, isOwnCopy);
        }

        if (library.Missing.Count > 0) return Unseen(unused);
        if (imports.Problem is not null) return new(TorrentUse.Unknown, $"Nothing in the library uses it, but it isn't known whether it still has to be imported. {imports.Problem}", unused, Freed(torrent));
        var waiting = imports.Queue[entry.DownloadId ?? ""].Select(queued => queued.Entry).ToList();
        if (waiting.Count > 0) return new(TorrentUse.WaitingForImport, waiting.Select(queued => queued.Problem).FirstOrDefault(problem => problem is not null) is { } problem ? $"It can't be imported: {problem}" : "It is waiting to be imported.", unused, Freed(torrent));
        if (imports.Imports[entry.DownloadId ?? ""].Any())
        {
            if (never.Count > 0) return new(TorrentUse.NeverImported, $"Only a part of it was in your library. As far as is known {Name(never)} not, so this may be the only copy.", unused, Freed(torrent), MayBeOnlyCopy: true);
            var copies = main.Select(file => _library.Value[file.File.SizeBytes].FirstOrDefault(other => other.FileId != file.Here!.FileId)).ToList();
            return copies.All(copy => copy is not null)
                ? new(TorrentUse.NoLongerNeeded, $"{library.TitleAt(copies[0]!.Path)?.Title ?? "Your library"} has a copy of its own, so nothing uses these files.", unused, Freed(torrent))
                : new(TorrentUse.NoLongerNeeded, "It was in your library once, and nothing there uses it anymore.", unused, Freed(torrent));
        }

        return entry.FinishedAt is { } finished && now - finished < TimeToImport
            ? new(TorrentUse.WaitingForImport, "It just finished, so it may still be imported.", unused, Freed(torrent))
            : new(TorrentUse.NeverImported, "As far as is known it was never in your library, so this may be the only copy.", unused, Freed(torrent), MayBeOnlyCopy: true);

        Verdict Unseen(long bytes) => new(TorrentUse.Unknown, $"The files of {string.Join(" and ", library.Missing)} can't be found in the media folder, so it isn't known whether those use it. See Settings, Folders.", bytes);
        static string Name(List<string> files) => files.Count == 1 ? $"{files[0]} was" : $"{Text.Number(files.Count)} of them, like {files[0]}, were";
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
            ?? (file.Links > names.Count ? "a place outside the media folder" : null);
    }

    private bool IsShared(SeenTorrent torrent) => torrent.Files.Any(file => file.Here is not null && _owners.GetValueOrDefault(file.Here.Path) > 1);

    private long Freed(SeenTorrent torrent) => IsShared(torrent) ? 0 : DiskScan.BytesFreedBy(torrent.Files.Select(file => file.Here).OfType<DiskFile>());

    /// <summary>Whether a file is a movie or an episode, and not something that comes with one.</summary>
    public static bool IsMainVideo(string path, long sizeBytes) => new TorrentFile(path.Replace('\\', '/'), sizeBytes, true) is var file && IsVideo(path) && !IsSample(file) && !IsExtra(file);

    private static bool IsSample(TorrentFile file) => Path.GetFileNameWithoutExtension(file.Path).Contains("sample", StringComparison.OrdinalIgnoreCase) && file.SizeBytes < 300L << 20;

    private static bool IsExtra(TorrentFile file) => file.Path.Split('/').SkipLast(1).Any(Extras.Contains) || Path.GetFileNameWithoutExtension(file.Path).EndsWith("-trailer", StringComparison.OrdinalIgnoreCase);

    private (bool CanGo, DateTime? At, string About) Apply(TrackerRule? rule, DownloadEntry entry)
    {
        if (entry.Source is null) return (false, null, " It has no tracker, so no rule is about it.");
        if (rule is null) return (false, null, $" It stays, because {entry.Source} has no rule.");
        var seeded = (entry.SeedingSeconds ?? 0) / 86_400.0;
        var past = $"it was uploaded for {Text.Days(Math.Floor(seeded * 10) / 10)}{(entry.Ratio is { } done ? $" with a ratio of {done:0.##}" : "")}";
        if (seeded >= rule.MinimumDays || (rule.MinimumRatio is { } ratio && entry.Ratio >= ratio)) return (true, null, $" It can go: {past}, and {Describe(rule)}.");
        var isSeeding = entry.State == DownloadState.Seeding;
        return (false, isSeeding ? now.AddDays(rule.MinimumDays - seeded) : null, $" It has to stay for now: {past}, and {Describe(rule)}.{(isSeeding ? "" : " It is stopped, so this doesn't change.")}");
    }

    public static string Describe(TrackerRule rule) =>
        rule.MinimumDays <= 0 ? $"{rule.Tracker} asks for nothing" : $"{rule.Tracker} asks for {Text.Days(rule.MinimumDays)}{(rule.MinimumRatio is { } ratio ? $" or a ratio of {ratio:0.##}" : "")}";
}
