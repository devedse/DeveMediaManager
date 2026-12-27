using System.Globalization;
using System.Security.Cryptography;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Duplicates;

/// <summary>
/// Finds files with the same contents. Reading everything would take days, so this compares the size and three pieces of
/// each file. Whether they are really the same, down to the last byte, is checked right before they are linked.
/// </summary>
public sealed class DuplicateFinder(AppDbContext db, MediaDisk disk, ListState lists, JobQueue jobs, TimeProvider time)
{
    public const string CheckedAtSetting = "DuplicatesCheckedAt";
    public const string Group = "duplicates";
    private const int PieceSize = 256 * 1024;

    /// <summary>Something that changed this recently may still be written to.</summary>
    private static readonly TimeSpan StillBusy = TimeSpan.FromHours(1);

    /// <summary>
    /// What never changes once it is there. Linked files are one file, so with something like the disk of a virtual machine or
    /// a database, a backup would change together with the original.
    /// </summary>
    private static readonly HashSet<string> NeverChanging = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".m4v", ".ts", ".m2ts", ".mov", ".wmv", ".webm", ".mpg", ".mpeg", ".vob", ".flv", ".ogm", ".divx", ".iso",
        ".flac", ".mp3", ".m4a", ".m4b", ".aac", ".ac3", ".dts", ".ogg", ".opus", ".wav", ".wma", ".ape", ".aiff", ".dsf", ".mka",
        ".rar", ".zip", ".7z", ".tar", ".gz", ".xz", ".bz2", ".nfo", ".srt", ".sub", ".idx", ".sup", ".jpg", ".jpeg", ".png", ".cbz", ".cbr", ".epub", ".pdf"
    };

    /// <summary>Returns the job when it is time to look again.</summary>
    public async Task<Job?> FindDueAsync(CancellationToken ct)
    {
        if (!await db.IsEnabledAsync(FeatureCatalog.Duplicates, ct) || !disk.IsThere) return null;
        var options = await db.GetOptionsAsync<DuplicateOptions>(FeatureCatalog.Duplicates, ct);
        var now = time.GetUtcNow();
        if (TimeZoneInfo.ConvertTime(now, time.LocalTimeZone).Hour != options.Hour) return null;
        // Half a day less, because it doesn't start at exactly the same minute every time.
        if (await SyncWorker.GetDateAsync(db, CheckedAtSetting, ct) is { } last && now.UtcDateTime - last < TimeSpan.FromDays(options.EveryDays - 0.5)) return null;
        return CreateCheck($"Runs every {(options.EveryDays == 1 ? "day" : $"{options.EveryDays} days")} at {options.Hour:00}:00", ActivityStart.Schedule);
    }

    public static Job CreateCheck(string reason, string triggeredBy) => JobQueue.Create(JobKind.FindDuplicates, new { }, "Look for duplicate files", reason, triggeredBy, "find-duplicates");

    public async Task RunAsync(IActivityLog log, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await db.SetSettingAsync(CheckedAtSetting, now.ToString("O", CultureInfo.InvariantCulture));
        var inputs = await lists.GetInputsAsync(FeatureCatalog.Duplicates, ct);
        var options = await db.GetOptionsAsync<DuplicateOptions>(FeatureCatalog.Duplicates, ct);
        disk.Forget();
        var scan = await disk.ScanAsync(ct);
        foreach (var folder in scan.Unreadable) await log.WarnAsync("This app may not look in this folder", folder);

        var files = scan.Files.Where(file => file.SizeBytes >= (long)options.MinimumMegabytes << 20 && now - file.Facts.ChangedAt >= StillBusy && NeverChanges(file.Path)).ToList();
        var candidates = files.GroupBy(file => file.SizeBytes).Where(group => group.Select(file => file.FileId).Distinct().Count() > 1).ToList();
        await log.InfoAsync($"{Text.Count(files.Count, "file")} of at least {options.MinimumMegabytes} MB, of which {Text.Number(candidates.Sum(group => group.Count()))} have the same size as another one", bytes: files.DistinctBy(file => file.FileId).Sum(file => file.SizeBytes));

        var different = (await db.DuplicateSets.AsNoTracking().ToListAsync(ct)).Where(set => set.State == DuplicateState.Different).ToDictionary(FilesOf);
        var sets = new List<DuplicateSet>();
        foreach (var group in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var pieces = new Dictionary<string, string?>();
            foreach (var file in group.DistinctBy(file => file.FileId)) pieces[file.FileId] = await ReadPiecesAsync(file, log, ct);
            foreach (var same in group.Where(file => pieces[file.FileId] is not null).GroupBy(file => pieces[file.FileId]))
                if (same.Select(file => file.FileId).Distinct().Count() > 1) sets.AddRange(Describe(same.ToList()));
        }

        foreach (var set in sets.Where(set => different.ContainsKey(FilesOf(set)))) (set.State, set.FreesBytes, set.Explanation) = (DuplicateState.Different, 0, different[FilesOf(set)].Explanation);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.DuplicateSets.ExecuteDeleteAsync(ct);
            db.DuplicateSets.AddRange(sets);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }

        await lists.SetAsync(FeatureCatalog.Duplicates, inputs);
        var ready = sets.Where(set => set.State == DuplicateState.Found).ToList();
        await log.InfoAsync(ready.OrderByDescending(set => set.FreesBytes).Take(500).Select(set => new ActivityLine($"The same {Text.Number(set.Files.Select(file => file.FileId).Distinct().Count())} times", set.Files[0].Path, set.FreesBytes)));
        log.Summarize(ready.Count == 0 ? "No files take up space twice." : $"{Text.Count(ready.Count, "file takes", "files take")} up space more than once. Linking them gives back {Text.Size(ready.Sum(set => set.FreesBytes))}.");
        await RunAutoAsync(ct);
    }

    /// <summary>The parts of an archive are called .r00, .r01 and so on, or .001.</summary>
    internal static bool NeverChanges(string path) => Path.GetExtension(path) is var ending && (NeverChanging.Contains(ending) || (ending.Length == 4 && ending[1] is 'r' or 'R' or >= '0' and <= '9' && char.IsAsciiDigit(ending[^1]) && char.IsAsciiDigit(ending[^2])));

    /// <summary>What someone saw when they chose it. Every check makes new ones, and a number is never used twice.</summary>
    public static string SeenOf(DuplicateSet set) => Fingerprint.Of(set.Id);

    private static string FilesOf(DuplicateSet set) => string.Join('|', set.Files.Select(file => $"{file.FileId} {file.ChangedAt:O}").Distinct().Order());

    /// <summary>Hard links only work between files on the same disk, so what is on another one makes a set of its own.</summary>
    private static IEnumerable<DuplicateSet> Describe(List<DiskFile> same)
    {
        var perVolume = same.GroupBy(file => file.Volume).Where(volume => volume.Select(file => file.FileId).Distinct().Count() > 1).ToList();
        if (perVolume.Count == 0)
        {
            yield return Create(same, DuplicateState.Impossible, 0, "They are on different disks or mounts, and a hard link can't go from one to the other.");
            yield break;
        }

        foreach (var volume in perVolume)
        {
            // Everything becomes a link to one of them: one that every program can read, and then the one that has the most names
            // already, and so the least to change.
            var copies = volume.GroupBy(file => file.FileId).OrderByDescending(names => names.First().Facts.IsReadableByAll).ThenByDescending(names => names.First().Facts.IsReadableByGroup).ThenByDescending(names => names.Count()).ThenByDescending(names => names.First().Links).ThenBy(names => names.First().Path, StringComparer.Ordinal).ToList();
            var possible = copies.Skip(1).Where(names => copies[0].First().Facts.IsAsReadableAs(names.First().Facts)).ToList();
            var freed = possible.Where(names => names.Count() >= names.First().Links).Sum(names => names.First().SizeBytes);
            yield return Create(copies.SelectMany(names => names), freed > 0 ? DuplicateState.Found : DuplicateState.Impossible, freed,
                freed > 0 ? null : possible.Count == 0 ? NotReadable : "They also have names outside the media folder, so linking them here gives no space back.");
        }
    }

    public const string NotReadable = "They have different owners or permissions. As a link, not everyone who uses them could still read them.";

    private static DuplicateSet Create(IEnumerable<DiskFile> files, DuplicateState state, long frees, string? explanation) =>
        new() { SizeBytes = files.First().SizeBytes, FreesBytes = frees, State = state, Explanation = explanation, Files = files.Select(file => file.ToFound()).ToList() };

    /// <summary>The start, the middle and the end. Returns null when it can't be read.</summary>
    private static async Task<string?> ReadPiecesAsync(DiskFile file, IActivityLog log, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(file.Path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.RandomAccess });
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[PieceSize];
            foreach (var start in new[] { 0, file.SizeBytes / 2, Math.Max(0, file.SizeBytes - PieceSize) })
            {
                stream.Position = start;
                hash.AppendData(buffer, 0, await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct));
            }

            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await log.WarnAsync("This file can't be read", file.Path);
            return null;
        }
    }

    public async Task RunAutoAsync(CancellationToken ct)
    {
        var setting = await db.GetSettingAsync(FeatureCatalog.Duplicates, ct);
        if (setting is not { Enabled: true, Mode: RemovalMode.Auto }) return;
        var ready = await db.DuplicateSets.AsNoTracking().Where(set => set.State == DuplicateState.Found).OrderByDescending(set => set.FreesBytes).ToListAsync(ct);
        await jobs.AddAsync(ready.Select(set => CreateJob(set, true, ActivityStart.Schedule, Group)).ToList(), ct);
    }

    public static Job CreateJob(DuplicateSet set, bool isAutomatic, string triggeredBy, string group) => JobQueue.Create(JobKind.LinkDuplicates, new DuplicateLinker.Payload(set.Id, isAutomatic),
        $"Link the copies of {Path.GetFileName(set.Files[0].Path)}", $"{(isAutomatic ? "" : "Chosen by hand. ")}The same file takes up space {Text.Number(set.Files.Select(file => file.FileId).Distinct().Count())} times.", triggeredBy, group);
}
