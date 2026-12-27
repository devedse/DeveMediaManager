using System.Collections.Concurrent;
using System.Net;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Torrents;

/// <summary>The files of a finished torrent only change when someone gives them another name, and asking for them takes a request per torrent.</summary>
public sealed class TorrentFileCache
{
    /// <summary>Makes sure that the files of a torrent are asked for again, together with those of the others in the same folder.</summary>
    public void Forget(int connectionId, string hash)
    {
        if (!Files.TryRemove((connectionId, hash), out var torrent)) return;
        foreach (var (key, other) in Files)
            if (key.ConnectionId == connectionId && (other.Folder is null || torrent.Folder is null || IsSameOrIn(other.Folder, torrent.Folder) || IsSameOrIn(torrent.Folder, other.Folder))) Files.TryRemove(key, out _);
    }

    public static bool IsSameOrIn(string path, string folder) => path == folder || path.StartsWith(folder.TrimEnd('/', '\\') + "/", StringComparison.Ordinal);

    /// <summary>With the name and the place it had, because those change as well then.</summary>
    public ConcurrentDictionary<(int ConnectionId, string Hash), (string? Folder, string Name, IReadOnlyList<TorrentFile> Files)> Files { get; } = [];
}

/// <summary>Reads the torrents of a client, and finds their files on this disk.</summary>
public sealed class TorrentReader(AppDbContext db, ServiceStore services, FolderSettings folders, TorrentFileCache cache)
{
    private const int RequestsAtOnce = 6;

    /// <summary>From this number on, a list that is suddenly empty is seen as a mistake.</summary>
    private const int ManyTorrents = 5;

    /// <summary>What qBittorrent can put behind the name of a file that isn't finished.</summary>
    public const string UnfinishedEnding = ".!qB";

    /// <param name="scan">Null when the media folder isn't connected. Then none of the files is found.</param>
    public async Task<List<SeenTorrent>> ReadAsync(ConfiguredService<ITorrentSource> source, DiskScan? scan, CancellationToken ct)
    {
        var (service, id) = (services.ToEndpoint(source.Connection), source.Connection.Id);
        var entries = (await source.Integration.GetDownloadsAsync(service, ct)).DistinctBy(entry => entry.ExternalId).ToList();
        if (entries.Any(entry => entry.ExternalId.Length == 0)) throw ServiceHttp.Unexpected(service, "ids of the torrents");
        var known = await db.Torrents.CountAsync(t => t.ServiceConnectionId == id, ct);
        if (entries.Count == 0 && known >= ManyTorrents) throw new ServiceException(ServiceProblem.BadAnswer, $"{source.Connection.Name} says that it has no torrents at all, while there were {Text.Number(known)} last time. That is probably a mistake. If it really is empty now, disconnect it here and connect it again.");

        var files = new Dictionary<string, List<(TorrentFile File, string Path)>>();
        var incomplete = new HashSet<string>();
        foreach (var chunk in entries.Chunk(RequestsAtOnce))
            foreach (var (entry, list) in await Task.WhenAll(chunk.Select(async entry => (entry, await GetFilesAsync(source.Integration, service, entry, ct)))))
            {
                if (list is null) incomplete.Add(entry.ExternalId);
                files[entry.ExternalId] = (list ?? []).Select(file => (file, SeenTorrent.PathOf(entry, file))).ToList();
            }

        // A few files of each are enough to find the folders, and what isn't finished can still be somewhere else.
        var map = scan is null ? null : await folders.FindAsync(id, scan, entries.Where(entry => entry.Percent == 100).SelectMany(entry => files[entry.ExternalId].Take(3).Select(file => new PathMap.Sample(file.Path, file.File.SizeBytes, file.File.Path.Split('/').Length))), ct);
        return entries.Select(entry => new SeenTorrent(id, entry, files[entry.ExternalId].Select(file => (file.File, map?.ToLocal(file.Path, mustBeCertain: true) is { } here ? scan!.Find(here) : map?.ToLocal(file.Path + UnfinishedEnding, mustBeCertain: true) is { } unfinished ? scan!.Find(unfinished) : null)).ToList()) { Map = map, IsComplete = !incomplete.Contains(entry.ExternalId) }).ToList();
    }

    /// <summary>Makes sure that the files of a torrent are asked for again.</summary>
    public void Forget(TorrentRecord torrent) => cache.Forget(torrent.ServiceConnectionId, torrent.Hash);

    private async Task<IReadOnlyList<TorrentFile>?> GetFilesAsync(ITorrentSource source, ServiceEndpoint service, DownloadEntry entry, CancellationToken ct)
    {
        if (cache.Files.TryGetValue((service.Id, entry.ExternalId), out var known) && known.Folder == entry.Folder && known.Name == entry.Name) return known.Files;
        try
        {
            var files = await source.GetFilesAsync(service, entry, ct);
            if (entry.Percent == 100 && files is { Count: > 0 }) cache.Files[(service.Id, entry.ExternalId)] = (entry.Folder, entry.Name, files);
            return files;
        }
        catch (ServiceException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return []; // Somebody removed it while this was reading the others.
        }
    }
}
