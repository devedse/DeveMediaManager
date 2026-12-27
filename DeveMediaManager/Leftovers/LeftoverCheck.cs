using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Leftovers;

/// <summary>
/// Looks in the folders of the download clients for what nothing needs anymore: failed downloads, what stayed behind
/// after an import, fakes with a program in them, and files that no torrent has.
/// </summary>
public sealed class LeftoverCheck(AppDbContext db, ServiceStore services, ImportHistory importHistory, LibraryFolders libraryFolders, FolderSettings folders, TorrentReader torrents, MediaDisk disk, ListState lists, JobQueue jobs, TimeProvider time)
{
    public const string Group = "leftovers";

    /// <summary>
    /// No movie or series needs these, and a download with one of them is mostly a fake. Not .com, because names like
    /// "Downloaded from www.example.com" are common and harmless.
    /// </summary>
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".scr", ".bat", ".cmd", ".msi", ".pif", ".vbs", ".vbe", ".jse", ".wsf", ".wsh", ".ps1", ".lnk", ".hta", ".cpl", ".zipx", ".arj", ".lzh" };

    /// <summary>Folders that people and programs use for something else than finished downloads.</summary>
    private static readonly HashSet<string> OtherUse = new(StringComparer.OrdinalIgnoreCase)
        { "incomplete", "intermediate", "inter", "temp", "tmp", "blackhole", "watch", "torrentfiles", "torrents-files", "queue", "nzb", "scripts" };

    /// <summary>Someone may just be unpacking or copying it.</summary>
    private static readonly TimeSpan StillBusy = TimeSpan.FromHours(6);

    /// <summary>How long after an import a folder can still change because of it.</summary>
    private static readonly TimeSpan TimeToImport = TimeSpan.FromDays(1);

    /// <summary>A file or folder that may be left behind.</summary>
    /// <param name="Torrent">The torrent that has the folder it is in. Null when it is in no folder of a torrent.</param>
    private sealed record Candidate(int ConnectionId, string Path, IReadOnlyList<DiskFile> Files, bool IsFolder, DownloadEntry? Torrent = null)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }

    public async Task RunAsync(IActivityLog log, bool isOwnActivity, CancellationToken ct)
    {
        var sources = await services.GetAsync<IDownloadSource>(ct);
        var reason = sources.Count == 0 ? "no download client is connected" : !await db.IsEnabledAsync(FeatureCatalog.Leftovers, ct) ? "the Leftovers page is turned off" : !disk.IsThere ? "the media folder isn't connected to this app" : null;
        if (reason is not null)
        {
            if (isOwnActivity) log.Summarize($"Nothing to do: {reason}.");
            return;
        }

        var inputs = await lists.GetInputsAsync(FeatureCatalog.Leftovers, ct); // Before it looks: what changes in the meantime isn't in the list.
        var scan = await disk.ScanAsync(ct);
        Clients clients;
        try
        {
            // Before anything can stop this: someone wants to see where the folders are, whatever else is wrong.
            clients = await ReadClientsAsync(sources, scan, log, ct);
        }
        catch (ServiceException ex)
        {
            db.ChangeTracker.Clear();
            await lists.SetProblemAsync(FeatureCatalog.Leftovers, ex.Message);
            await log.ErrorAsync($"{ex.Message} What was left behind the last time stays on the list.");
            return;
        }

        var library = await libraryFolders.FindAsync(scan, ct);
        if (library.Problem is not null)
        {
            await lists.SetProblemAsync(FeatureCatalog.Leftovers, library.Problem);
            await log.WarnAsync($"What was left behind the last time stays on the list. {library.Problem}");
            return;
        }

        var imports = await importHistory.ReadAsync(log, ct);
        if (imports.Problem is not null)
        {
            await lists.SetProblemAsync(FeatureCatalog.Leftovers, imports.ProblemForPage);
            return; // What was found last time stays.
        }

        var found = await FindAsync(clients, scan, library, imports, ct);
        await StoreAsync(found, ct);
        await lists.SetAsync(FeatureCatalog.Leftovers, inputs);
        await lists.SetProblemAsync(FeatureCatalog.Leftovers, null);
        var ready = found.Where(leftover => leftover.CanGo).ToList();
        await log.InfoAsync(found.GroupBy(leftover => leftover.Reason).OrderBy(group => group.Key).Select(group => new ActivityLine($"Left behind, {Describe(group.Key)}: {Text.Number(group.Count())}", null, group.Sum(leftover => leftover.SizeBytes))));
        if (isOwnActivity) log.Summarize($"{Text.Count(found.Count, "item")} left behind, {Text.Size(found.Sum(leftover => leftover.SizeBytes))}. {Text.Count(ready.Count, "can go", "can go")}, which gives back {Text.Size(ready.Sum(leftover => leftover.FreesBytes))}.");
        await RunAutoAsync(log, ct);
    }

    /// <summary>
    /// Judges one leftover again, with everything as it is right now. It is about to be removed, and since the last check
    /// something can have started to use it.
    /// </summary>
    /// <returns>Null when it isn't there anymore.</returns>
    /// <exception cref="RemovalException">When it isn't left behind anymore, or when nobody knows.</exception>
    public async Task<Leftover?> LookAgainAsync(Leftover known, IActivityLog log, CancellationToken ct)
    {
        if (!Path.Exists(known.Path)) return null;
        var scan = await disk.RefreshAsync([known.Path], ct);
        var library = await libraryFolders.FindAsync(scan, ct);
        if (library.Problem is not null) throw new RemovalException($"{known.Name} stays. {library.Problem}");
        if (library.Touches(known.Path)) throw new RemovalException($"{known.Name} is a part of your library now, so it stays.");
        if (scan.FilesIn(known.Path).Select(file => library.FindSymbolicLink(scan, file.Path)).FirstOrDefault(link => link is not null) is { } link) throw new RemovalException($"{link} is a link to it, so it stays.");
        var imports = await importHistory.ReadAsync(log, ct);
        if (imports.Problem is not null) throw new RemovalException($"{known.Name} stays, because it isn't known what still has to be imported. {imports.Problem}");
        var clients = await ReadClientsAsync(await services.GetAsync<IDownloadSource>(ct), scan, null, ct);
        return (await FindAsync(clients, scan, library, imports, ct)).FirstOrDefault(leftover => leftover.Path == known.Path)
            ?? throw new RemovalException($"{known.Name} is no longer left behind, because something uses it again. So it stays.");
    }

    /// <summary>What someone saw of a leftover when they chose it, or what was found.</summary>
    public static string SeenOf(Leftover leftover) =>
        Fingerprint.Of(leftover.Path, leftover.Reason, leftover.QueueConnectionId, leftover.Files.OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => new object?[] { file.Path, file.SizeBytes, file.FileId, file.ChangedAt, file.UsedAt is null }));

    private static string Describe(LeftoverReason reason) => reason switch
    {
        LeftoverReason.Suspicious => "with a program in it",
        LeftoverReason.Failed => "failed",
        LeftoverReason.Imported => "imported already",
        LeftoverReason.WithoutTorrent => "without a torrent",
        LeftoverReason.NeverImported => "never imported",
        LeftoverReason.Busy => "still busy",
        _ => "unknown"
    };

    private sealed record Client(ServiceConnection Connection, bool IsTorrents, List<string> Roots, IReadOnlyList<DownloadEntry> Entries, PathMap Map);

    /// <param name="Taken">What a client still uses. The folder of one can be inside that of another, so this is about all of them.</param>
    /// <param name="TakenNames">The same for what has no place here, or not yet.</param>
    /// <param name="Own">The folders of torrents of which every file was found, so whatever else is in there isn't theirs.</param>
    private sealed record Clients(List<Client> All, HashSet<string> Taken, HashSet<string> TakenNames, IReadOnlyList<(int ConnectionId, string Folder, DownloadEntry Torrent)> Own);

    /// <summary>What the download clients have, and where their folders are here.</summary>
    /// <exception cref="ServiceException">When one of them can't be reached. Then nobody knows what it still uses.</exception>
    private async Task<Clients> ReadClientsAsync(IReadOnlyList<ConfiguredService<IDownloadSource>> sources, DiskScan scan, IActivityLog? log, CancellationToken ct)
    {
        var clients = new List<Client>();
        var (taken, takenNames) = (new HashSet<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var own = new List<(int ConnectionId, string Folder, DownloadEntry Torrent)>();
        // For what isn't finished, or of which something wasn't found, the name is all there is.
        var (unsure, unsureNames) = (new HashSet<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var source in sources)
        {
            var (connection, service) = (source.Connection, services.ToEndpoint(source.Connection));
            var places = await source.Integration.GetFoldersAsync(service, ct);
            IReadOnlyList<DownloadEntry> entries;
            PathMap map;
            if (source.Integration is ITorrentSource torrentSource)
            {
                var seen = await torrents.ReadAsync(new ConfiguredService<ITorrentSource>(torrentSource, connection), scan, ct);
                entries = seen.Select(torrent => torrent.Entry).ToList();
                map = seen.FirstOrDefault()?.Map ?? await folders.FindAsync(connection.Id, scan, [], ct);
                foreach (var torrent in seen)
                {
                    takenNames.Add(torrent.Entry.Name);
                    // Where the client says that it is, also when its list of files is about something else.
                    if (LastPart(torrent.Entry.Folder) is { } last) takenNames.Add(last);
                    // Without a folder of its own, it says the one that all of them are in.
                    if (torrent.Entry.Folder != torrent.Entry.SavePath && map.ToLocal(torrent.Entry.Folder) is { } folder) taken.Add(folder);
                    foreach (var (file, here) in torrent.Files)
                    {
                        takenNames.Add(file.Path.Split('/')[0]);
                        if (here is not null) taken.Add(here.Path);
                    }

                    var tops = torrent.Files.Where(file => file.Here is not null && file.File.Path.Contains('/')).Select(file => Parents(file.Here!.Path).ElementAt(file.File.Path.Count(letter => letter == '/') - 1)).Distinct().ToList();
                    if (torrent is { IsComplete: true, Files.Count: > 0, Entry: { Percent: 100, State: not DownloadState.Failed } } && torrent.Files.All(file => file.Here is not null || !file.File.IsWanted))
                    {
                        own.AddRange(tops.Select(top => (connection.Id, top, torrent.Entry)));
                        continue;
                    }

                    unsure.UnionWith(tops);
                    unsureNames.UnionWith(torrent.Files.Select(file => file.File.Path.Split('/')[0]).Append(torrent.Entry.Name).Append(LastPart(torrent.Entry.Folder) ?? torrent.Entry.Name));
                }
            }
            else
            {
                entries = await source.Integration.GetDownloadsAsync(service, ct);
                map = await folders.FindAsync(connection.Id, scan, entries.Where(entry => entry.State is DownloadState.Finished or DownloadState.Failed).Select(entry => new PathMap.Sample(entry.Folder ?? "")).Concat(places.Completed.Select(place => new PathMap.Sample(place))), ct);
            }

            var roots = places.Completed.Concat(places.Categories).Concat(entries.Select(entry => entry.SavePath).OfType<string>()).Distinct().Select(place => map.ToLocal(place, mustBeCertain: true)).OfType<string>().Where(place => place != scan.Root).Distinct().ToList();
            foreach (var place in places.Working.Select(place => map.ToLocal(place)).OfType<string>()) taken.Add(place);
            if (roots.Count == 0 && log is not null) await log.InfoAsync($"The download folder of {connection.Name} can't be found in the media folder. You can choose it under Settings, Folders.");
            clients.Add(new(connection, source.Integration is ITorrentSource, roots, entries, map));
        }

        // Two torrents can share a folder, and then both have to be known.
        return new(clients, taken, takenNames, own.Where(place => !unsure.Contains(place.Folder) && !unsureNames.Contains(Path.GetFileName(place.Folder))).DistinctBy(place => place.Folder).ToList());
    }

    private async Task<List<Leftover>> FindAsync(Clients read, DiskScan scan, LibraryMap library, ImportHistory.State imports, CancellationToken ct)
    {
        var (clients, taken, takenNames, own) = read;
        var allRoots = clients.SelectMany(client => client.Roots).ToHashSet();
        var downloads = clients.SelectMany(client => client.Entries).Select(entry => entry.DownloadId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var takenOrAbove = taken.Concat(allRoots).SelectMany(Parents).Concat(taken).Concat(allRoots).ToHashSet();
        bool IsFree(string path) => !takenOrAbove.Contains(path) && !Parents(path).Any(taken.Contains) && !library.Touches(path) && !Path.GetFileName(path).StartsWith('.');

        var (options, now) = (await db.GetOptionsAsync<LeftoverOptions>(FeatureCatalog.Leftovers, ct), time.GetUtcNow().UtcDateTime);
        var found = new Dictionary<string, Leftover>();
        // The usenet clients first: they know their own folder best, also when it is inside the one for torrents.
        foreach (var client in clients.OrderBy(client => client.IsTorrents))
        {
            if (client.IsTorrents && client.Entries.Count == 0) continue; // Everything would look as if its torrent is gone.
            foreach (var root in client.Roots)
            {
                var candidates = scan.FoldersIn(root).Where(folder => !OtherUse.Contains(Path.GetFileName(folder))).Select(folder => new Candidate(client.Connection.Id, folder, scan.FilesIn(folder), true))
                    .Concat(scan.FilesIn(root).Where(file => Path.GetDirectoryName(file.Path) == root).Select(file => new Candidate(client.Connection.Id, file.Path, [file], false)));
                foreach (var candidate in candidates.Where(candidate => IsFree(candidate.Path) && !found.ContainsKey(candidate.Path)))
                {
                    if (client.IsTorrents && takenNames.Contains(WithoutEnding(candidate.Name))) continue; // Its torrent isn't finished, or its files were not found.
                    if (candidate.Files.Any(file => library.FindSymbolicLink(scan, file.Path) is not null)) continue; // The library stops working without it.
                    var leftover = client.IsTorrents ? JudgeWithoutTorrent(candidate, library, scan) : Judge(candidate, client.Entries, client.Map, imports, downloads);
                    Finish(leftover, candidate, options, scan, now);
                    found.Add(candidate.Path, leftover);
                }
            }
        }

        foreach (var candidate in own.Where(place => !allRoots.Contains(place.Folder)).SelectMany(place => FindExtras(place.ConnectionId, place.Folder, place.Torrent)))
        {
            if (candidate.Files.Count == 0 || found.ContainsKey(candidate.Path) || candidate.Files.Any(file => library.FindSymbolicLink(scan, file.Path) is not null)) continue;
            var leftover = imports.Queue[candidate.Torrent!.DownloadId ?? ""].Any() ? Create(candidate, LeftoverReason.Busy, $"It is in the folder of the torrent {candidate.Torrent.Name}, which still has to be imported.") : JudgeWithoutTorrent(candidate, library, scan);
            Finish(leftover, candidate, options, scan, now);
            found.Add(candidate.Path, leftover);
        }

        return found.Values.ToList();

        // What is in the folder of a torrent and isn't a part of it, such as what someone unpacked there.
        IEnumerable<Candidate> FindExtras(int connectionId, string folder, DownloadEntry torrent)
        {
            bool IsExtra(string path) => !takenOrAbove.Contains(path) && !library.Touches(path) && Path.GetFileName(path) is var name && !name.StartsWith('.') && !name.EndsWith(TorrentReader.UnfinishedEnding, StringComparison.OrdinalIgnoreCase);
            foreach (var file in scan.FilesIn(folder).Where(file => Path.GetDirectoryName(file.Path) == folder && IsExtra(file.Path))) yield return new(connectionId, file.Path, [file], false, torrent);
            foreach (var inside in scan.FoldersIn(folder))
            {
                if (IsExtra(inside)) yield return new(connectionId, inside, scan.FilesIn(inside), true, torrent);
                // A folder that is taken as a whole belongs to something else.
                else if (takenOrAbove.Contains(inside) && !taken.Contains(inside) && !allRoots.Contains(inside))
                    foreach (var extra in FindExtras(connectionId, inside, torrent)) yield return extra;
            }
        }
    }

    private static Leftover Create(Candidate candidate, LeftoverReason reason, string explanation) =>
        new() { ServiceConnectionId = candidate.ConnectionId, Path = candidate.Path, Name = candidate.Name, IsFolder = candidate.IsFolder, Reason = reason, Explanation = explanation };

    /// <summary>What went wrong according to NZBGet, for example FAILURE/PAR, in words.</summary>
    internal static string DescribeFailure(DownloadEntry entry) => entry.Detail switch
    {
        "FAILURE/HEALTH" or "DELETED/HEALTH" => "The download failed, because too much of it was missing.",
        "FAILURE/PAR" => "The download failed, because it was damaged and couldn't be repaired.",
        "FAILURE/UNPACK" => "The download failed, because it couldn't be unpacked.",
        "FAILURE/MOVE" => "The download failed, because its files couldn't be moved to their folder.",
        "FAILURE/BAD" or "DELETED/BAD" => "The download was marked as bad.",
        _ when entry.State == DownloadState.Removed => "The download was removed from the download client, and its files stayed.",
        null => "The download failed.",
        var detail => $"The download failed ({detail}).",
    };

    private static string WithoutEnding(string name) => name.EndsWith(TorrentReader.UnfinishedEnding, StringComparison.OrdinalIgnoreCase) ? name[..^TorrentReader.UnfinishedEnding.Length] : name;

    private static DiskFile? FindProgram(Candidate candidate) => candidate.Files.FirstOrDefault(file => Programs.Contains(Path.GetExtension(file.Name)));

    private static Leftover JudgeWithoutTorrent(Candidate candidate, LibraryMap library, DiskScan scan)
    {
        var start = candidate.Torrent is { } torrent ? $"It is in the folder of the torrent {torrent.Name}, but that doesn't have it" : "No torrent has it";
        // Nobody knows what it was for, so a program in it doesn't have to be a fake.
        if (FindProgram(candidate) is { } program) return Create(candidate, LeftoverReason.WithoutTorrent, $"{start}, and there is a program in it: {program.Name}. Look whether you still want it.");
        var title = candidate.Files.SelectMany(scan.LinksOf).Select(file => library.TitleAt(file.Path)).FirstOrDefault(place => place is not null);
        return Create(candidate, LeftoverReason.WithoutTorrent, title is not null ? $"{start}. {title.Title} has the same files under a name of its own, so that stays."
            : candidate.Files.Any(file => file.Links > scan.LinksOf(file).Count) ? $"{start}. It has another name in a place that this app can't see, so look whether you still want it."
            : $"{start}. Nothing in the library uses it either, so look whether you still want it.");
    }

    /// <param name="downloads">What Radarr and Sonarr call everything that a client has.</param>
    private static Leftover Judge(Candidate candidate, IReadOnlyList<DownloadEntry> entries, PathMap map, ImportHistory.State imports, HashSet<string> downloads)
    {
        var entry = entries.Where(entry => entry.Detail is not ("DELETED/DUPE" or "DELETED/COPY" or "DELETED/GOOD")).Where(entry => map.ToLocal(entry.Folder) == candidate.Path || LastPart(entry.Folder) == candidate.Name || entry.Name == candidate.Name || (!candidate.IsFolder && entry.Name == Path.GetFileNameWithoutExtension(candidate.Name)))
            // A second attempt says nothing about the first one, which is what is in the folder. NZBGet refuses it when it had the
            // same thing before, and it can forget the first one earlier.
            .OrderByDescending(entry => entry.State is DownloadState.Downloading or DownloadState.Paused).ThenByDescending(entry => entry.State == DownloadState.Finished).ThenByDescending(entry => entry.FinishedAt).FirstOrDefault();
        if (entry?.State is DownloadState.Downloading or DownloadState.Paused) return Create(candidate, LeftoverReason.Busy, "It is still being downloaded.");

        // Another download can have the same name. So with a number of its own only that counts, and without one it can't be
        // about something that a client has under a number.
        var queued = imports.All.FirstOrDefault(queued => entry?.DownloadId is { } own ? own.Equals(queued.Entry.DownloadId, StringComparison.OrdinalIgnoreCase)
            : (queued.Entry.DownloadId is null || !downloads.Contains(queued.Entry.DownloadId)) && (LastPart(queued.Entry.Path) == candidate.Name || queued.Entry.Title == candidate.Name));
        Leftover With(Leftover leftover)
        {
            if (queued.Entry is not null) (leftover.QueueConnectionId, leftover.QueueId, leftover.QueueDownloadId) = (queued.ConnectionId, queued.Entry.Id, queued.Entry.DownloadId);
            return leftover;
        }

        var name = Path.GetFileNameWithoutExtension(candidate.Name);
        // The client can have forgotten it, and then the name is all there is. It was imported when it came in, or later: an
        // older one was another download.
        var changedAt = ChangedAt(candidate);
        var records = (entry?.DownloadId is { } id ? imports.Imports[id]
            : imports.Imports.SelectMany(group => group).Where(record => (record.SourceTitle == candidate.Name || record.SourceTitle == name) && record.ImportedAt >= changedAt - TimeToImport)).ToList();
        // Only for what Radarr or Sonarr asked for: someone can also download a program because they want it.
        if (FindProgram(candidate) is { } program && (queued.Entry is not null || (entry?.DownloadId is not null && records.Count == 0)))
            return With(Create(candidate, LeftoverReason.Suspicious, $"There is a program in it: {program.Name}. A movie or series never needs that, so it is probably a fake."));
        if (queued.Entry is { } waiting) return With(waiting.Problem is null ? Create(candidate, LeftoverReason.Busy, "It is waiting to be imported.") : Create(candidate, LeftoverReason.NeverImported, $"It can't be imported: {waiting.Problem}"));
        if (entry?.State is DownloadState.Failed or DownloadState.Removed) return Create(candidate, LeftoverReason.Failed, DescribeFailure(entry));

        if (entry is null && records.Any(record => IsTorrent(record.DownloadId))) return Create(candidate, LeftoverReason.Unknown, "It came from a torrent, and none of the connected clients has that. Another one may still be using it.");
        var names = records.Select(record => record.FileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var videos = candidate.Files.Where(file => TorrentJudge.IsVideo(file.Name) && !file.Name.Contains("sample", StringComparison.OrdinalIgnoreCase)).ToList();
        if (records.Count > 0 && videos.Count == 0) return Create(candidate, LeftoverReason.Imported, "Everything in it was imported. This is what stayed behind.");
        if (records.Count > 0 && videos.All(video => names.Contains(video.Name))) return Create(candidate, LeftoverReason.Imported, "It was imported, and this copy stayed behind.");
        if (records.Count > 0) return Create(candidate, LeftoverReason.NeverImported, $"Only a part of it was imported. {videos.First(video => !names.Contains(video.Name)).Name} was not.");
        return entry is not null
            ? Create(candidate, LeftoverReason.NeverImported, "It was downloaded, but as far as is known it never got into your library.")
            : Create(candidate, LeftoverReason.Unknown, "The download client doesn't know it, and neither does Radarr or Sonarr.");
    }

    /// <summary>Unpacked files keep the date they had in the archive, so the folder says more about when something last happened.</summary>
    private static DateTime ChangedAt(Candidate candidate) => candidate.Files.Select(file => file.Facts.ChangedAt).Append(candidate.IsFolder ? Directory.GetLastWriteTimeUtc(candidate.Path) : DateTime.UnixEpoch).Max();

    /// <summary>Radarr and Sonarr call a torrent by its hash. What comes from Usenet has a shorter number.</summary>
    private static bool IsTorrent(string? downloadId) => downloadId is { Length: 40 or 64 } && downloadId.All(char.IsAsciiHexDigit);

    private static void Finish(Leftover leftover, Candidate candidate, LeftoverOptions options, DiskScan scan, DateTime now)
    {
        leftover.Files = candidate.Files.Select(file =>
        {
            var names = scan.LinksOf(file);
            return file.ToFound(names.Select(name => name.Path).FirstOrDefault(name => !DiskScan.IsIn(name, candidate.Path)) ?? (file.Links > names.Count ? TorrentJudge.Elsewhere : null));
        }).ToList();
        leftover.SizeBytes = candidate.Files.Sum(file => file.SizeBytes);
        leftover.FreesBytes = DiskScan.BytesFreedBy(candidate.Files);
        leftover.ChangedAt = ChangedAt(candidate);
        if (scan.Unreadable.Any(folder => DiskScan.IsIn(folder, candidate.Path)))
        {
            leftover.Explanation += " This app can't look in all of its folders, so it stays.";
            return;
        }

        if (leftover.Reason != LeftoverReason.Busy && now - leftover.ChangedAt < StillBusy) (leftover.Reason, leftover.Explanation) = (LeftoverReason.Busy, "Something changed in it just now, so it may still be busy.");
        // A fake keeps Radarr or Sonarr waiting for something that will never come, so there is no point in keeping it longer.
        var isOldEnough = leftover is { Reason: LeftoverReason.Suspicious, QueueId: not null } || now - leftover.ChangedAt >= TimeSpan.FromDays(options.MinimumDays);
        leftover.CanGo = leftover.Reason != LeftoverReason.Busy && options.Reasons.Contains(leftover.Reason) && isOldEnough;
    }

    /// <summary>Remembers what was found out about one leftover, so the page tells why it stays.</summary>
    public async Task StoreAsync(Leftover leftover, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Leftovers.Where(l => l.Path == leftover.Path).ExecuteDeleteAsync(ct);
        db.ChangeTracker.Clear();
        db.Leftovers.Add(leftover);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task StoreAsync(List<Leftover> found, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Leftovers.ExecuteDeleteAsync(ct);
        db.Leftovers.AddRange(found);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    public async Task RunAutoAsync(IActivityLog? log, CancellationToken ct)
    {
        if (await db.FeatureSettings.FirstOrDefaultAsync(f => f.Key == FeatureCatalog.Leftovers.Key, ct) is not { Enabled: true, Mode: RemovalMode.Auto, Auto.PausedBecause: null } setting) return;
        var all = await db.Leftovers.AsNoTracking().ToListAsync(ct);
        var ready = all.Where(leftover => leftover.CanGo).OrderByDescending(leftover => leftover.FreesBytes).ToList();
        setting.Auto.LastRunAt = time.GetUtcNow().UtcDateTime;
        if (ready.Count > setting.Auto.MostAtOnce(all.Count))
        {
            setting.Auto.PausedBecause = $"Suddenly {Text.Count(ready.Count, "item")} can go, while no more than {Text.Number(setting.Auto.MostAtOnce(all.Count))} at once is normal. Look at the list, and turn it on again if it is right.";
            if (log is not null) await log.WarnAsync($"Leftovers are no longer removed automatically. {setting.Auto.PausedBecause}");
        }
        else
        {
            setting.Auto.Lower(ready.Count);
            await jobs.AddAutomaticAsync(ready.Select(leftover => CreateJob(leftover, true, ActivityStart.Schedule, Group)).ToList(), ct);
        }

        await db.SaveChangesAsync(ct);
    }

    public static Job CreateJob(Leftover leftover, bool isAutomatic, string triggeredBy, string group) => JobQueue.Create(JobKind.RemoveLeftover, new LeftoverRemover.Payload(leftover.Path, isAutomatic, SeenOf(leftover)),
        $"Remove the leftover {leftover.Name}", isAutomatic ? leftover.Explanation : $"Chosen by hand. {leftover.Explanation}", triggeredBy, group);

    private static string? LastPart(string? path) => path?.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();

    private static IEnumerable<string> Parents(string path)
    {
        for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder)) yield return folder;
    }
}
