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
    /// <param name="Seen">See <see cref="TitleKey.SeenOf"/>: the row could stand for something else by the time this runs.</param>
    /// <param name="Seasons">Null for the whole title.</param>
    /// <param name="RuleId">The automatic rule that wants it. Null when someone chose it by hand.</param>
    public sealed record Payload(int ItemId, string? Seen, MediaKind Kind, string Title, int[]? Seasons, int? RuleId);

    public async Task RunAsync(Payload job, IActivityLog log, CancellationToken ct)
    {
        var item = await db.AllMediaItems.AsSplitQuery().Include(m => m.Seasons).Include(m => m.Requests).Include(m => m.ServiceConnection).FirstOrDefaultAsync(m => m.Id == job.ItemId, ct);
        if (item is null)
        {
            log.Summarize("It was gone already.");
            return;
        }

        if (item.IsLeftOut) throw new RemovalException($"{job.Title} is in a library that this app doesn't have to look at anymore, so it stays.");
        if (TitleKey.SeenOf(item) != job.Seen) throw new RemovalException($"What is known about {job.Title} changed since it was {(job.RuleId is null ? "chosen" : "found")}, so it stays. Look at it again first.");
        if (!await MayGoAsync(item, job.RuleId, log, ct)) return;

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
        if (details.Folder is not null && details.Folder != item.Path) throw new RemovalException($"{connection.Name} has it in another folder than at the last sync, {details.Folder}, so it stays. Sync first.");
        var files = details.Files.Where(file => job.Seasons is null || (file.SeasonNumber is { } season && job.Seasons.Contains(season))).ToList();
        if (job.Seasons is not null && files.Count == 0)
        {
            await ForgetAsync(item, job.Seasons, ct);
            log.Summarize("There are no files of it anymore.");
            return;
        }

        CheckFiles(item, files, job.Seasons, connection.Name);
        var local = await FindFilesAsync(item, files, job.Seasons is null ? details.Folder : null, connection.Name, job.RuleId is not null, ct);
        await CheckPlayingAsync(item, job.RuleId is not null, log, ct);
        var isLastCopy = await IsLastCopyAsync(item, ct);
        var requests = await FindRequestsAsync(item, ct);
        var space = await MeasureAsync(files, local, log);

        // All of that took a moment, and from here on there is no way back.
        if (await remover.FindTitleAsync(service, item.Kind, item.ExternalId, ct) is not { } now || now.Folder != details.Folder || !now.Files.ToHashSet().SetEquals(details.Files))
            throw new RemovalException($"{connection.Name} is busy with it right now, so it stays for now.");
        if (!await MayGoAsync(item, job.RuleId, log, ct)) return;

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

    /// <summary>Someone can exclude it or change the rule at any moment, also while this is busy with it.</summary>
    private async Task<bool> MayGoAsync(MediaItem item, int? ruleId, IActivityLog log, CancellationToken ct)
    {
        var all = await db.KeptTitles.AsNoTracking().Where(k => k.Kind == item.Kind && (k.RuleId == KeptTitle.EveryRule || k.RuleId == ruleId)).ToListAsync(ct);
        if (new ExcludedTitles(all).Find(item) is [var kept, ..])
            throw new RemovalException($"{kept.KeptBy} excluded {item.Title}, so it stays.");
        if (ruleId is not { } id || await StillMatchesAsync(item, id, ct)) return true;
        log.Summarize("It stays: the rule doesn't find it anymore.");
        return false;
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

    /// <summary>What came in after the last sync is something that nobody saw, and that no rule looked at.</summary>
    private static void CheckFiles(MediaItem item, List<TitleFile> files, int[]? seasons, string name)
    {
        var known = seasons is null ? item.SizeBytes : item.Seasons.Where(season => seasons.Contains(season.SeasonNumber)).Sum(season => season.SizeBytes);
        if (files.Sum(file => file.SizeBytes) != known || (item.NewestEpisodeAt is { } newest && files.Any(file => file.AddedAt > newest)))
            throw new RemovalException($"{name} has other files of it than at the last sync, so it stays. Sync first.");
    }

    /// <param name="Folder">When all of it goes, and not only the files that the service knows.</param>
    /// <param name="Files">The files that the service knows. Without facts it is a symbolic link.</param>
    private sealed record LocalFiles(string? Folder, IReadOnlyList<(string Path, FileFacts? Facts)> Files);

    /// <summary>
    /// Finds the files on this disk, and checks what else is in the folder: Radarr and Sonarr remove all of it. Returns null
    /// when this app can't see them.
    /// </summary>
    /// <param name="folder">The folder that the service removes, the way it calls that. Null when it only removes the files.</param>
    private async Task<LocalFiles?> FindFilesAsync(MediaItem item, List<TitleFile> files, string? folder, string name, bool isAutomatic, CancellationToken ct)
    {
        if (!disk.IsThere) return null;
        var scan = await disk.RefreshAsync([], ct);
        var library = await libraryFolders.FindAsync(scan, ct);
        var map = library.Maps.GetValueOrDefault(item.ServiceConnectionId);
        if (folder is null)
        {
            var each = files.Select(file => map?.ToLocal(file.Path)).OfType<string>().Select(path => (path, FileFacts.Read(path))).ToList();
            return each.Count == files.Count && each.All(file => file.Item2 is not null) && files.Count > 0 ? new LocalFiles(null, each) : null;
        }

        // A rule has to be sure that it is this folder. With another one that looks like it, it would check the wrong one.
        var here = map?.ToLocal(folder, mustBeCertain: isAutomatic);
        if (here is null || !Directory.Exists(here))
            return isAutomatic ? throw new RemovalException($"Its folder can't be found in the media folder with certainty, so this app can't see what else would go. {folder} is where {name} has it. See Settings, Folders.") : null;
        var above = folder.TrimEnd('/', '\\');
        var found = new List<(string Path, FileFacts? Facts)>();
        foreach (var file in files)
        {
            var path = file.Path.StartsWith(above, StringComparison.Ordinal) && file.Path[above.Length..] is ['/' or '\\', .. var rest] ? Path.Combine([here, .. rest.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)]) : null;
            if (path is not null && (FileFacts.Read(path) is not null || new FileInfo(path).LinkTarget is not null)) found.Add((path, FileFacts.Read(path)));
            else if (isAutomatic) throw new RemovalException($"{file.Path} is a file that {name} has of it, but it isn't in {here}. So this app can't see what else would go. See Settings, Folders.");
            else return null;
        }

        foreach (var other in library.All.Where(place => place.ItemId != item.Id && DiskScan.IsIn(place.Path, here)))
        {
            var service = await db.AllMediaItems.Where(m => m.Id == other.ItemId).Select(m => m.ServiceConnection!).AsNoTracking().FirstAsync(ct);
            // The media server can know the same file as something else.
            if (services.FindIntegration(service.Type) is not ILibrarySource && (other.Path == here || found.Any(file => file.Path == other.Path))) continue;
            throw new RemovalException($"{other.Title} of {service.Name} is in the same folder, and {name} removes that whole folder. So it stays. Give each of them a folder of its own first.");
        }

        // With a rule nobody saw that there is something else in it. Someone who chooses the title by hand sees it in the activity.
        if (!isAutomatic) return new LocalFiles(here, found);
        if (scan.Unreadable.FirstOrDefault(path => DiskScan.IsIn(path, here)) is { } hidden) throw new RemovalException($"This app may not look in {hidden}, so it can't see what else would go. So it stays.");
        var known = found.Select(file => file.Facts?.FileId).ToHashSet();
        if (FilesIn(here).FirstOrDefault(file => FileFacts.Read(file) is { } facts && !known.Contains(facts.FileId) && TorrentJudge.IsMainVideo(Path.GetRelativePath(here, file), facts.SizeBytes)) is { } unknown)
            throw new RemovalException($"There is a video in its folder that {name} doesn't know, {Path.GetRelativePath(here, unknown)}. {name} removes the whole folder, so it stays.");
        return new LocalFiles(here, found);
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
        !await db.AllMediaItems.AnyAsync(m => m.Id != item.Id && m.Kind == item.Kind && ((item.TmdbId != null && m.TmdbId == item.TmdbId) || (item.TvdbId != null && m.TvdbId == item.TvdbId)), ct);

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

    /// <summary>Works out how much space comes back. Returns null when this app can't see the files.</summary>
    private static async Task<Space?> MeasureAsync(List<TitleFile> files, LocalFiles? local, IActivityLog log)
    {
        Space? space = null;
        if (local is not null)
        {
            var known = local.Files.Select(file => file.Path).ToHashSet();
            var rest = local.Folder is null ? [] : FilesIn(local.Folder).Where(path => !known.Contains(path)).Select(path => (Path: path, Facts: FileFacts.Read(path))).Where(file => file.Facts is not null).ToList();
            await log.InfoAsync(rest.OrderByDescending(file => file.Facts!.Value.SizeBytes).Take(200).Select(file => new ActivityLine("Goes with it, because it is in the same folder", file.Path, file.Facts!.Value.SizeBytes)));
            var facts = local.Files.Where(file => file.Facts is not null).Concat(rest).GroupBy(file => file.Facts!.Value.FileId).ToList();
            long Sum(Func<int, int, bool> isIncluded) => facts.Where(names => isIncluded(names.Count(), names.First().Facts!.Value.Links)).Sum(names => names.First().Facts!.Value.SizeBytes);
            space = new Space([.. known], Sum((names, links) => names >= links), Sum((names, links) => names < links));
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

        if (seasons is null || item.SizeBytes == 0) db.AllMediaItems.Remove(item);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}
