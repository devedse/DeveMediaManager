using System.Globalization;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Library;
using DeveMediaManager.Services;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Removal;

/// <summary>
/// Removes one title, or some of its seasons, from everything that knows it. Everything that could be a reason not to is
/// checked before the first change, so it either happens completely or not at all.
/// </summary>
public sealed class TitleRemover(AppDbContext db, ServiceStore services, TitleRules rules, LibraryFolders libraryFolders, MediaDisk disk)
{
    /// <param name="Key">See <see cref="TitleKey"/>: the row could stand for something else by the time this runs.</param>
    /// <param name="Seasons">Null for the whole title.</param>
    /// <param name="RuleId">The automatic rule that wants it. Null when someone chose it by hand.</param>
    public sealed record Payload(int ItemId, string Key, MediaKind Kind, string Title, int[]? Seasons, int? RuleId);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        var item = await db.MediaItems.AsSplitQuery().Include(m => m.Seasons).Include(m => m.Requests).Include(m => m.ServiceConnection).FirstOrDefaultAsync(m => m.Id == job.ItemId, ct);
        if (item is null)
        {
            log.Summarize("It was gone already.");
            return;
        }

        if (TitleKey.For(item) != job.Key) throw new RemovalException($"What is known about {job.Title} changed since it was chosen, so it stays. Look at it again first.");

        await CheckKeptAsync(item, job.RuleId, ct);
        if (job.RuleId is { } ruleId && !await StillMatchesAsync(item, ruleId, ct))
        {
            log.Summarize("It stays: the rule doesn't find it anymore.");
            return;
        }

        var connection = item.ServiceConnection!;
        var service = services.ToEndpoint(connection);
        if (services.FindIntegration(connection.Type) is not ITitleRemover remover) throw new RemovalException($"{connection.Name} has no way to remove something.");
        if (await remover.FindTitleAsync(service, item.Kind, item.ExternalId, ct) is not { } details)
        {
            await ForgetAsync(item, null, ct);
            await log.InfoAsync($"{connection.Name} doesn't have it anymore");
            log.Summarize("It was gone already.");
            return;
        }

        CheckIdentity(item, details, connection.Name);
        var files = details.Files.Where(file => job.Seasons is null || (file.SeasonNumber is { } season && job.Seasons.Contains(season))).ToList();
        if (job.Seasons is not null && files.Count == 0)
        {
            await ForgetAsync(item, job.Seasons, ct);
            log.Summarize("There are no files of it anymore.");
            return;
        }

        var folder = job.Seasons is null && services.FindIntegration(connection.Type) is ILibrarySource ? await CheckFolderAsync(item, files, connection.Name, job.RuleId is not null, ct) : null;
        await CheckPlayingAsync(item, job.RuleId is not null, log, ct);
        var isLastCopy = await IsLastCopyAsync(item, ct);
        var requests = await FindRequestsAsync(item, ct);
        var space = await MeasureAsync(item, files, folder, log, ct);

        disk.Forget();
        IReadOnlyList<string> waiting = [];
        if (job.Seasons is null) await remover.RemoveTitleAsync(service, item.Kind, item.ExternalId, ct);
        else waiting = await remover.RemoveSeasonsAsync(service, item.ExternalId, job.Seasons.ToHashSet(), ct);
        await log.InfoAsync(services.FindIntegration(connection.Type) is ILibrarySource
            ? job.Seasons is null ? $"{connection.Name} removed it, and its lists will not add it again" : $"{connection.Name} removed {Text.Seasons(job.Seasons)}, and doesn't look for new files"
            : $"{connection.Name} removed it");
        foreach (var download in waiting) await log.InfoAsync($"{connection.Name} will not import \"{download}\" anymore, which would have brought it back");

        // From here on the files are gone, so whatever else goes wrong must not keep the rest from being cleaned up.
        var isGone = await CheckGoneAsync(remover, service, item, job.Seasons, space, log, ct);
        var freed = isGone && details.RecycleBin is null ? space?.Bytes ?? 0 : 0;
        if (freed > 0) await log.FreedAsync(freed);
        await RefreshServersAsync(item, log, ct);
        await ClearRequestsAsync(requests, isLastCopy, job.Seasons is not null, log, ct);
        if (job.RuleId is { } id) await CountAsync(id, ct);
        await ForgetAsync(item, job.Seasons, ct);
        log.Summarize(!isGone ? "Not everything is gone. See what happened below."
            : details.RecycleBin is { } bin ? $"It is in the recycle bin of {connection.Name}, {bin.Path}. {Text.Size(space?.Bytes ?? files.Sum(file => file.SizeBytes))} comes back when that is emptied{(bin.Days > 0 ? $", after {Text.Count(bin.Days, "day")}" : ", and it doesn't do that by itself")}."
            : space is null ? $"Removed {Text.Size(files.Sum(file => file.SizeBytes))}. This app can't see the files, so it doesn't know whether a download still uses them."
            : $"{(freed > 0 ? $"{Text.Size(freed)} is free again." : "This gave no space back yet.")}{(space.StillLinked > 0 ? $" A download still uses {Text.Size(space.StillLinked)}, see the Torrents page." : "")}");
    }

    private async Task CheckKeptAsync(MediaItem item, int? ruleId, CancellationToken ct)
    {
        var all = await db.KeptTitles.AsNoTracking().Where(k => k.Kind == item.Kind && (k.RuleId == KeptTitle.EveryRule || k.RuleId == ruleId)).ToListAsync(ct);
        if (new ExcludedTitles(all).Find(item) is [var kept, ..])
            throw new RemovalException($"{kept.KeptBy} excluded {item.Title}, so it stays.");
    }

    /// <summary>Between finding it and now, someone may have watched it, asked for it, or changed the rule.</summary>
    private async Task<bool> StillMatchesAsync(MediaItem item, int ruleId, CancellationToken ct)
    {
        if (await db.TitleRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == ruleId, ct) is not { Mode: RemovalMode.Auto, Auto.PausedBecause: null } rule) return false;
        var filter = TitleFilter.Parse(rule.FiltersJson, rule.Kind);
        if (await rules.FindProblemAsync(rule.Kind, filter, ct) is { } problem) throw new RemovalException(problem);
        return (await rules.FindAsync(rule.Kind, filter, ruleId, ct)).Items.Any(found => found.Id == item.Id);
    }

    private static void CheckIdentity(MediaItem item, TitleDetails details, string name)
    {
        var isSame = item.TmdbId is not null && details.TmdbId is not null ? item.TmdbId == details.TmdbId
            : item.TvdbId is not null && details.TvdbId is not null ? item.TvdbId == details.TvdbId
            : MediaMatcher.Normalize(item.Title) == MediaMatcher.Normalize(details.Title);
        if (!isSame) throw new RemovalException($"{name} has \"{details.Title}\" in the place where \"{item.Title}\" was. Nothing was removed. Sync first.");
    }

    /// <summary>
    /// Radarr and Sonarr remove the whole folder of a title, with everything in it. Returns that folder as this app sees it, or
    /// null when it can't see it.
    /// </summary>
    private async Task<string?> CheckFolderAsync(MediaItem item, List<TitleFile> files, string name, bool isAutomatic, CancellationToken ct)
    {
        if (!disk.IsThere) return null;
        var library = await libraryFolders.FindAsync(await disk.ScanAsync(ct, MediaDisk.OldestForFolders), ct);
        if (library.All.FirstOrDefault(place => place.ItemId == item.Id)?.Path is not { } folder || !Directory.Exists(folder))
            return isAutomatic ? throw new RemovalException($"Its folder can't be found in the media folder, so this app can't see what else would go. {item.Path} is where {name} has it. See Settings, Folders.") : null;
        var known = files.Select(file => Path.GetFileName(file.Path.Replace('\\', '/'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var other in library.All.Where(place => place.ItemId != item.Id && DiskScan.IsIn(place.Path, folder)))
        {
            var service = await db.MediaItems.Where(m => m.Id == other.ItemId).Select(m => m.ServiceConnection!).AsNoTracking().FirstAsync(ct);
            // The media server can know the same file as something else.
            if (services.FindIntegration(service.Type) is not ILibrarySource && (other.Path == folder || known.Contains(Path.GetFileName(other.Path)))) continue;
            throw new RemovalException($"{other.Title} of {service.Name} is in the same folder, and {name} removes that whole folder. So it stays. Give each of them a folder of its own first.");
        }

        // With a rule nobody saw that there is something else in it. Someone who chooses the title by hand sees it in the activity.
        if (isAutomatic && FilesIn(folder).FirstOrDefault(file => TorrentJudge.IsMainVideo(Path.GetRelativePath(folder, file), new FileInfo(file).Length) && !known.Contains(Path.GetFileName(file))) is { } unknown)
            throw new RemovalException($"There is a video in its folder that {name} doesn't know, {Path.GetFileName(unknown)}. {name} removes the whole folder, so it stays.");
        return folder;
    }

    private static IEnumerable<string> FilesIn(string folder) => Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true });

    private async Task CheckPlayingAsync(MediaItem item, bool isAutomatic, IActivityLog log, CancellationToken ct)
    {
        foreach (var server in await services.GetAsync<IMediaServer>(ct))
        {
            var keys = KeysOf(item, server.Connection.Id);
            if (keys.Count == 0) continue;
            try
            {
                if ((await server.Integration.GetPlayingAsync(services.ToEndpoint(server.Connection), ct)).FirstOrDefault(session => keys.Contains(session.RatingKey)) is { } playing)
                    throw new RemovalException($"{playing.UserName} is watching it right now, so it stays.");
            }
            catch (ServiceException ex) when (!isAutomatic)
            {
                await log.WarnAsync($"{ex.Message} So it isn't known whether someone is watching it right now.");
            }
        }
    }

    private static List<string> KeysOf(MediaItem item, int connectionId)
    {
        var prefix = $"{connectionId}:";
        var keys = item.ServerKeys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Select(key => key[prefix.Length..]).ToList();
        if (item.ServiceConnectionId == connectionId) keys.Add(item.ExternalId.ToString(CultureInfo.InvariantCulture));
        return keys.Distinct().ToList();
    }

    /// <summary>With a second copy, e.g. in a Radarr for 4K, the title is still there and the request was still fulfilled.</summary>
    private async Task<bool> IsLastCopyAsync(MediaItem item, CancellationToken ct) =>
        !await db.MediaItems.AnyAsync(m => m.Id != item.Id && m.Kind == item.Kind && ((item.TmdbId != null && m.TmdbId == item.TmdbId) || (item.TvdbId != null && m.TvdbId == item.TvdbId)), ct);

    private sealed record Request(ConfiguredService<IRequestSource> Source, int MediaId);

    /// <summary>The services that have to forget it. Asks them something first, because removing it halfway helps nobody.</summary>
    private async Task<List<Request>> FindRequestsAsync(MediaItem item, CancellationToken ct)
    {
        var found = new List<Request>();
        foreach (var source in await services.GetAsync<IRequestSource>(ct))
        {
            var ids = item.Requests.Where(r => r.ServiceConnectionId == source.Connection.Id).Select(r => r.ExternalMediaId).OfType<int>().Distinct().ToList();
            if (ids.Count == 0) continue;
            await source.Integration.TestAsync(services.ToEndpoint(source.Connection), ct);
            found.AddRange(ids.Select(id => new Request(source, id)));
        }

        return found;
    }

    /// <param name="Files">Where the files are here. Only the ones that were found.</param>
    /// <param name="Bytes">What comes back when they are gone.</param>
    /// <param name="StillLinked">What doesn't, because something else uses the same files.</param>
    private sealed record Space(IReadOnlyList<string> Files, long Bytes, long StillLinked);

    /// <summary>
    /// Looks on the disk how much space comes back. Returns null when the media folder isn't connected or the files can't be
    /// found in it.
    /// </summary>
    /// <param name="folder">When all of it goes, and not only the files that the service knows.</param>
    private async Task<Space?> MeasureAsync(MediaItem item, List<TitleFile> files, string? folder, IActivityLog log, CancellationToken ct)
    {
        Space? space = null;
        if (disk.IsThere)
        {
            var map = (await libraryFolders.FindAsync(await disk.ScanAsync(ct, MediaDisk.OldestForFolders), ct)).Maps.GetValueOrDefault(item.ServiceConnectionId);
            var local = files.Select(file => map?.ToLocal(file.Path)).OfType<string>().ToList();
            var facts = local.Select(path => (Path: path, Facts: FileFacts.Read(path))).Where(file => file.Facts is not null).GroupBy(file => file.Facts!.Value.FileId).ToList();
            if (local.Count == files.Count && files.Count > 0)
            {
                var rest = folder is null ? [] : FilesIn(folder).Except(local).Select(path => (Path: path, Facts: FileFacts.Read(path))).Where(file => file.Facts is not null).ToList();
                await log.InfoAsync(rest.OrderByDescending(file => file.Facts!.Value.SizeBytes).Take(200).Select(file => new ActivityLine("Goes with it, because it is in the same folder", file.Path, file.Facts!.Value.SizeBytes)));
                facts = local.Select(path => (Path: path, Facts: FileFacts.Read(path))).Where(file => file.Facts is not null).Concat(rest).GroupBy(file => file.Facts!.Value.FileId).ToList();
                long Sum(Func<int, int, bool> isIncluded) => facts.Where(names => isIncluded(names.Count(), names.First().Facts!.Value.Links)).Sum(names => names.First().Facts!.Value.SizeBytes);
                space = new Space(local, Sum((names, links) => names >= links), Sum((names, links) => names < links));
            }
        }

        await log.InfoAsync(files.Select(file => new ActivityLine("Goes", file.Path, file.SizeBytes)));
        return space;
    }

    private static async Task<bool> CheckGoneAsync(ITitleRemover remover, ServiceEndpoint service, MediaItem item, int[]? seasons, Space? space, IActivityLog log, CancellationToken ct)
    {
        if (space is not null)
        {
            var left = space.Files.Where(File.Exists).ToList();
            // A service can answer before the last file is really gone.
            for (var i = 0; i < 20 && left.Count > 0; i++)
            {
                await Task.Delay(250, ct);
                left = left.Where(File.Exists).ToList();
            }

            foreach (var file in left) await log.WarnAsync($"{service.Name} says it is removed, but this file is still there", file, new FileInfo(file).Length);
            return left.Count == 0;
        }

        var after = await remover.FindTitleAsync(service, item.Kind, item.ExternalId, ct);
        var isGone = seasons is null ? after is null : after is null || !after.Files.Any(file => file.SeasonNumber is { } season && seasons.Contains(season));
        if (!isGone) await log.WarnAsync($"{service.Name} says it is removed, but still has it. Check its own logs.");
        return isGone;
    }

    private async Task RefreshServersAsync(MediaItem item, IActivityLog log, CancellationToken ct)
    {
        foreach (var server in await services.GetAsync<IMediaServer>(ct))
        {
            if (server.Connection.Id == item.ServiceConnectionId) continue; // It did the removing itself.
            foreach (var key in KeysOf(item, server.Connection.Id))
            {
                try
                {
                    await server.Integration.RefreshAsync(services.ToEndpoint(server.Connection), key, ct);
                    await log.InfoAsync($"{server.Connection.Name} looks at its folder again");
                }
                catch (ServiceException ex)
                {
                    await log.WarnAsync($"{ex.Message} It may still show {item.Title} until its next scan.");
                }
            }
        }
    }

    private async Task ClearRequestsAsync(List<Request> requests, bool isLastCopy, bool isPartly, IActivityLog log, CancellationToken ct)
    {
        foreach (var (source, mediaId) in requests)
        {
            var name = source.Connection.Name;
            if (!isLastCopy)
            {
                await log.InfoAsync($"The request in {name} stays, because there is another copy");
                continue;
            }

            try
            {
                if (isPartly) await source.Integration.CheckAvailabilityAsync(services.ToEndpoint(source.Connection), ct);
                else await source.Integration.ForgetTitleAsync(services.ToEndpoint(source.Connection), mediaId, ct);
                await log.InfoAsync(isPartly ? $"{name} checks which seasons are still there" : $"{name} forgot the request, so people can ask for it again");
            }
            catch (ServiceException ex)
            {
                await log.WarnAsync($"{ex.Message} So {name} may still say that it is there.");
            }
        }
    }

    private Task CountAsync(int ruleId, CancellationToken ct) => db.TitleRules.Where(r => r.Id == ruleId && r.Auto.Confirmed > 0).ExecuteUpdateAsync(set => set.SetProperty(r => r.Auto.Confirmed, r => r.Auto.Confirmed - 1), ct);

    /// <summary>Takes it off the pages right away, instead of after the next sync.</summary>
    private async Task ForgetAsync(MediaItem item, int[]? seasons, CancellationToken ct)
    {
        if (seasons is not null)
        {
            foreach (var season in item.Seasons.Where(s => seasons.Contains(s.SeasonNumber))) (season.SizeBytes, season.EpisodeFileCount, season.EpisodesOnDisk) = (0, 0, []);
            item.SizeBytes = item.Seasons.Sum(s => s.SizeBytes);
            item.EpisodeFileCount = item.Seasons.Sum(s => s.EpisodeFileCount);
            item.EpisodesVersion = null;
        }

        if (seasons is null || item.SizeBytes == 0) db.MediaItems.Remove(item);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}
