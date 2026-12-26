using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Removal;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Duplicates;

/// <summary>Replaces copies of a file by hard links to one of them, after comparing them byte for byte.</summary>
public sealed class DuplicateLinker(AppDbContext db, FileRemover files)
{
    private const int BlockSize = 4 << 20;

    public sealed record Payload(int SetId, bool IsAutomatic);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        if (await db.DuplicateSets.FirstOrDefaultAsync(s => s.Id == job.SetId, ct) is not { State: DuplicateState.Found } set)
        {
            log.Summarize("It was done already, or the files changed.");
            return;
        }

        if (job.IsAutomatic && await db.GetSettingAsync(FeatureCatalog.Duplicates, ct) is not { Enabled: true, Mode: RemovalMode.Auto })
        {
            log.Summarize("It stays as it is: this is no longer automatic.");
            return;
        }

        var copies = set.Files.GroupBy(file => file.FileId).ToList();
        var original = copies[0].First();
        var access = Check(original).Access;
        await log.InfoAsync("Stays, and the others become a link to it", original.Path, original.SizeBytes);
        long freed = 0;
        var (isDifferent, isLocked) = (false, false);
        foreach (var copy in copies.Skip(1))
        {
            foreach (var name in copy) Check(name);
            if (!Check(original).IsAsReadableAs(Check(copy.First())))
            {
                isLocked = true;
                await log.WarnAsync($"Stays as it is: whoever uses it now may not be allowed to read the other one ({access} instead of {Check(copy.First()).Access})", copy.First().Path, copy.First().SizeBytes);
                continue;
            }

            if (!await AreEqualAsync(original.Path, copy.First().Path, ct))
            {
                isDifferent = true;
                await log.WarnAsync("Not the same after all, so it stays as it is", copy.First().Path, copy.First().SizeBytes);
                continue;
            }

            // Comparing a big file takes minutes, and it may have changed since.
            Check(original);
            var before = Check(copy.First());
            if (before.Access != access) await log.InfoAsync($"It gets the owner and permissions of the other one: {access} instead of {before.Access}", copy.First().Path);
            foreach (var name in copy)
            {
                Check(name); // Each of them can be another file by now.
                files.ReplaceWithLink(name.Path, original.Path);
                if (FileFacts.Read(name.Path)?.FileId != original.FileId) throw new DiskException($"{name.Path} is still a file of its own. This disk may not support hard links.");
                await log.InfoAsync("Compared byte for byte, and is a link now", name.Path, name.SizeBytes);
            }

            if (copy.Count() < before.Links) continue;
            freed += copy.First().SizeBytes;
            await log.FreedAsync(copy.First().SizeBytes);
        }

        if (isDifferent && freed == 0) (set.State, set.FreesBytes, set.Explanation) = (DuplicateState.Different, 0, "They have the same size, start, middle and end, but the rest is different.");
        else if (isLocked && freed == 0) (set.State, set.FreesBytes, set.Explanation) = (DuplicateState.Impossible, 0, DuplicateFinder.NotReadable);
        else db.DuplicateSets.Remove(set);
        await db.SaveChangesAsync(ct);
        log.Summarize(freed > 0 ? $"{Text.Size(freed)} is free again. Every file is still where it was." : isLocked ? "They have different owners or permissions, so nothing changed." : "The files are not the same after all, so nothing changed.");
    }

    private static FileFacts Check(FoundFile file) =>
        FileFacts.Read(file.Path) is { } now && now.FileId == file.FileId && now.SizeBytes == file.SizeBytes && now.ChangedAt == file.ChangedAt ? now
            : throw new RemovalException($"{Path.GetFileName(file.Path)} changed since it was found, so it stays as it is. Look for duplicates again first.");

    private static async Task<bool> AreEqualAsync(string one, string other, CancellationToken ct)
    {
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.SequentialScan, BufferSize = 0 };
            await using var first = new FileStream(one, options);
            await using var second = new FileStream(other, options);
            var (left, right) = (new byte[BlockSize], new byte[BlockSize]);
            while (true)
            {
                var reads = await Task.WhenAll(first.ReadAtLeastAsync(left, BlockSize, false, ct).AsTask(), second.ReadAtLeastAsync(right, BlockSize, false, ct).AsTask());
                if (!left.AsSpan(0, reads[0]).SequenceEqual(right.AsSpan(0, reads[1]))) return false;
                if (reads[0] < BlockSize) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DiskException($"The files can't be compared: {ex.Message}", ex);
        }
    }
}
