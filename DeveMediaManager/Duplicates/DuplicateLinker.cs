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
            log.Summarize("Nothing to link: these files were already hardlinked or have changed.");
            return;
        }

        if (job.IsAutomatic && await db.GetSettingAsync(FeatureCatalog.Duplicates, ct) is not { Enabled: true, Mode: RemovalMode.Auto })
        {
            log.Summarize("Not linked: Auto has been turned off for duplicates.");
            return;
        }

        var copies = set.Files.GroupBy(file => file.FileId).ToList();
        var original = copies[0].First();
        var access = Check(original).Access;
        await log.InfoAsync("Keeping this file. The other copies become hardlinks to it", original.Path, original.SizeBytes);
        long freed = 0;
        var (isDifferent, isLocked) = (false, false);
        foreach (var copy in copies.Skip(1))
        {
            foreach (var name in copy) Check(name);
            if (!Check(original).IsAsReadableAs(Check(copy.First())))
            {
                isLocked = true;
                await log.WarnAsync($"Not linked: its owner or permissions are different ({Check(copy.First()).Access} instead of {access}), so some programs might no longer be able to read it", copy.First().Path, copy.First().SizeBytes);
                continue;
            }

            if (!await AreEqualAsync(original.Path, copy.First().Path, ct))
            {
                isDifferent = true;
                await log.WarnAsync("Not linked: the contents are different", copy.First().Path, copy.First().SizeBytes);
                continue;
            }

            // Comparing a big file takes minutes, and it may have changed since.
            Check(original);
            var before = Check(copy.First());
            if (before.Access != access) await log.InfoAsync($"The owner and permissions of this file change from {before.Access} to {access}", copy.First().Path);
            foreach (var name in copy)
            {
                files.ReplaceWithLink(name, original);
                if (FileFacts.Read(name.Path)?.FileId != original.FileId) throw new DiskException($"Not linked: {name.Path} is still a separate file. This disk may not support hardlinks.");
                await log.InfoAsync("Compared byte for byte and replaced with a hardlink", name.Path, name.SizeBytes);
            }

            if (copy.Count() < before.Links) continue;
            freed += copy.First().SizeBytes;
            await log.FreedAsync(copy.First().SizeBytes);
        }

        if (isDifferent && freed == 0) (set.State, set.FreesBytes, set.Explanation) = (DuplicateState.Different, 0, "These files have the same size, but different contents.");
        else if (isLocked && freed == 0) (set.State, set.FreesBytes, set.Explanation) = (DuplicateState.Impossible, 0, DuplicateFinder.NotReadable);
        else db.DuplicateSets.Remove(set);
        await db.SaveChangesAsync(ct);
        log.Summarize(freed > 0 ? $"Freed {Text.Size(freed)}. All files are still in the same place." : isLocked ? "Not linked: the files have different owners or permissions." : "Not linked: the contents of the files are different.");
    }

    private static FileFacts Check(FoundFile file) =>
        FileFacts.Read(file.Path) is { } now && now.FileId == file.FileId && now.SizeBytes == file.SizeBytes && now.ChangedAt == file.ChangedAt ? now
            : throw new RemovalException($"Not linked: {Path.GetFileName(file.Path)} has changed since the last check. Look for duplicates again.");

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
            throw new DiskException($"Unable to compare the files: {ex.Message}", ex);
        }
    }
}
