namespace DeveMediaManager.FakeServices;

/// <summary>The downloads, and what happens to the files when something is removed.</summary>
public sealed partial class FakeLibrary
{
    /// <summary>What Radarr and Sonarr imported.</summary>
    public List<FakeImport> Imports { get; private set; } = [];
    public List<FakeQueued> Queue { get; private set; } = [];

    /// <summary>How long Radarr and Sonarr keep what they remove. Null when they really remove it.</summary>
    public int? RecycleBinDays { get; set; }

    /// <summary>The downloads that Radarr and Sonarr were told to leave alone.</summary>
    public List<string> Ignored { get; } = [];

    /// <summary>What was removed from Radarr or Sonarr, but the media server didn't look at its folders since.</summary>
    public List<FakeTitle> StillInPlex { get; private set; } = [];

    /// <summary>The titles that the lists of Radarr and Sonarr may not add again.</summary>
    public List<int> Exclusions { get; } = [];
    public HashSet<(int SeriesId, int Season)> Unmonitored { get; } = [];

    /// <summary>The downloads that Radarr and Sonarr will not take again.</summary>
    public List<string> Blocked { get; } = [];

    /// <summary>What someone is watching, by its id in the media server.</summary>
    public List<(FakeTitle Title, FakePerson Person)> Playing { get; } = [];
    public bool PlexAllowsRemoving { get; set; } = true;
    public int AvailabilityChecks { get; set; }

    /// <summary>Everything that changed something, in order, such as "DELETE /radarr/api/v3/movie/3".</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Changes { get; } = [];

    /// <summary>Folders of downloads that no client knows: they were left behind. A file with a place in the library is a hardlink to it.</summary>
    public List<(string Folder, IReadOnlyList<FakeTorrentFile> Files)> Orphans { get; } = [];

    /// <summary>Where the files really are. Null when there are none, and only the services exist.</summary>
    public string? MediaRoot { get; set; }

    /// <summary>The torrent client moves what it removes to a recycle bin on the same disk.</summary>
    public bool MovesToTrash { get; set; }

    private void AddDownloads(List<FakeTitle> gone, DateTime now)
    {
        // The titles that are gone were removed from the library, but their torrents are still being uploaded.
        foreach (var (title, i) in gone.Select((title, i) => (title, i)))
        {
            if (i % 3 == 2) continue;
            var name = $"{title.Title.Replace(' ', '.')}.{(title.IsMovie ? title.Year : "S01")}.{(title.Is4K ? "2160p" : "1080p")}";
            var size = title.IsMovie ? title.SizeBytes : title.Seasons.Max(s => s.SizeBytes);
            var torrent = new FakeTorrent(name, $"/downloads/{(title.IsMovie ? "movies" : "tv")}", title.IsMovie ? "radarr" : "sonarr", Trackers[i % Trackers.Length], size, 1, "stalledUP", now.AddDays(-9 * (i + 1)), Math.Round(0.4 * (i + 1), 2)) { Files = [new($"{name}/{name}.mkv", size)] };
            Torrents.Add(torrent);
            // Radarr forgot about it together with the title, except for the last one.
            if (i % 3 == 0) AddImports(title, torrent.Hash.ToUpperInvariant(), name, [$"{torrent.Folder}/{name}/{name}.mkv"], torrent.AddedAt.AddHours(3));
        }

        // The same download at two trackers.
        if (Torrents.FirstOrDefault(t => t.Files.All(f => f.LibraryPath is null) && t.Progress >= 1) is { } shared)
            Torrents.Add(shared with { Tracker = "announce.delta.example", Ratio = 0.1, Hash = "00000000000000000000000000000000000000aa" });

        // One that the library has a copy of instead of a link.
        if (Titles.FirstOrDefault(t => t is { IsMovie: false, IsManaged: true } && Torrents.All(torrent => !torrent.Name.StartsWith(t.Title.Replace(' ', '.')))) is { } copied && copied.Seasons.FirstOrDefault(s => s.OnDisk.Count > 2) is { } season)
        {
            var name = $"{copied.Title.Replace(' ', '.')}.S{season.Number:00}.1080p";
            var files = season.OnDisk.Take(3).Select(e => new FakeTorrentFile($"{name}/{name}.E{e:00}.mkv", season.FileBytes, copied.EpisodeFile(season.Number, e), IsCopied: true)).ToList();
            var torrent = new FakeTorrent(name, "/downloads/tv", "sonarr", Trackers[^1], files.Sum(f => f.SizeBytes), 1, "stalledUP", now.AddDays(-20), 1.4) { Files = files };
            Torrents.Add(torrent);
            AddImports(copied, torrent.Hash.ToUpperInvariant(), name, files.Select(f => $"/downloads/tv/{f.Path}"), now.AddDays(-20));
        }

        // A fake with a program in it, which Radarr is stuck on.
        var fake = new FakeUsenetDownload(Usenet.Count + 1, "Glass.Expedition.2026.2160p.WEB", "movies", 2 * Gigabyte, "SUCCESS/ALL", now.AddDays(-2)) { Files = [new("Glass.Expedition.2026.2160p.WEB.exe", 2 * Gigabyte)] };
        Usenet.Add(fake);
        Queue.Add(new FakeQueued(501, true, fake.DownloadId.ToUpperInvariant(), fake.Name, $"/downloads/completed/movies/{fake.Name}", "No files found are eligible for import"));

        var unknown = new FakeUsenetDownload(Usenet.Count + 1, "Paper.Meridian.Extras.1080p.WEB", "movies", 6 * Gigabyte, "SUCCESS/ALL", now.AddDays(-45)) { Files = [new("Paper.Meridian.Extras.1080p.WEB.mkv", 6 * Gigabyte)] };
        Usenet.Add(unknown);
        Orphans.Add(("/downloads/completed/tv/Hollow.Signal.S01.1080p.WEB", [new("Hollow.Signal.S01E01.mkv", 2 * Gigabyte), new("Hollow.Signal.S01E02.mkv", 2 * Gigabyte)]));
        Orphans.Add(("/downloads/movies/Velvet.Summit.1999.1080p", [new("Velvet.Summit.1999.1080p.mkv", 7 * Gigabyte)]));
        Orphans.Add(("/downloads/tv/Silver.Carousel.S02.720p", [new("Silver.Carousel.S02E01.mkv", Gigabyte), new("Silver.Carousel.S02E02.mkv", Gigabyte)]));
    }

    /// <summary>
    /// Makes all files, so the app has something real to look at. They have the right size, but take up hardly any space:
    /// only the first part is written.
    /// </summary>
    public void CreateFiles(string root)
    {
        MediaRoot = Path.GetFullPath(root);
        foreach (var title in Titles)
        {
            if (title.IsMovie) Create(title.MovieFile, title.SizeBytes, title.MovieFile, title.AddedAt);
            foreach (var season in title.Seasons)
                foreach (var episode in season.OnDisk) Create(title.EpisodeFile(season.Number, episode), season.FileBytes, title.EpisodeFile(season.Number, episode), title.AddedAt);
        }

        foreach (var torrent in Torrents)
        {
            foreach (var file in torrent.Files)
            {
                var path = $"{torrent.Folder}/{file.Path}";
                if (File.Exists(ToLocal(path))) continue; // The same download at another tracker.
                if (file is { LibraryPath: not null, IsCopied: false })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ToLocal(path))!);
                    File.CreateHardLink(ToLocal(path), ToLocal(file.LibraryPath));
                }
                else
                {
                    Create(path, file.SizeBytes, file.LibraryPath ?? path, torrent.AddedAt);
                }
            }
        }

        foreach (var download in Usenet)
            foreach (var file in download.Files) Create($"/downloads/completed/{download.Category}/{download.Name}/{file.Path}", file.SizeBytes, $"{download.Name}/{file.Path}", download.FinishedAt);
        foreach (var (folder, files) in Orphans)
        {
            Directory.CreateDirectory(ToLocal(folder));
            foreach (var file in files)
            {
                if (file.LibraryPath is null) Create($"{folder}/{file.Path}", file.SizeBytes, $"{folder}/{file.Path}", new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc));
                else File.CreateHardLink(ToLocal($"{folder}/{file.Path}"), ToLocal(file.LibraryPath));
            }
        }

        foreach (var folder in Directory.EnumerateDirectories(MediaRoot, "*", SearchOption.AllDirectories)) Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-30));
    }

    /// <summary>Every service calls the folders something else, just like containers do.</summary>
    public string ToLocal(string path) =>
        path.StartsWith("/downloads/completed", StringComparison.Ordinal) ? $"{MediaRoot}/usenet{path["/downloads".Length..]}"
        : path.StartsWith("/downloads", StringComparison.Ordinal) ? $"{MediaRoot}/torrents{path["/downloads".Length..]}"
        : $"{MediaRoot}/library{path["/media".Length..]}";

    private void Create(string path, long size, string contents, DateTime at)
    {
        var local = ToLocal(path);
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        using (var file = File.Create(local))
        {
            file.Write(System.Text.Encoding.UTF8.GetBytes(contents)[..(int)Math.Min(size, System.Text.Encoding.UTF8.GetByteCount(contents))]);
            file.SetLength(size);
        }

        File.SetLastWriteTimeUtc(local, at);
    }

    private void DeleteFile(string path)
    {
        if (MediaRoot is null) return;
        var local = ToLocal(path);
        if (File.Exists(local)) File.Delete(local);
        for (var folder = Path.GetDirectoryName(local)!; Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any() && Path.GetDirectoryName(folder) is { } parent && parent.Length > MediaRoot.Length + 10; folder = parent) Directory.Delete(folder);
    }

    private static IEnumerable<string> FilesOf(FakeTitle title) => title.IsMovie ? [title.MovieFile] : title.Seasons.SelectMany(s => s.OnDisk.Select(e => title.EpisodeFile(s.Number, e)));

    /// <summary>For the services that manage titles: they remove the files as well, and forget that they ever imported it.</summary>
    public void RemoveTitle(FakeTitle title, bool inPlexAsWell, bool withFiles = true)
    {
        Titles = Titles.Where(t => t != title).ToList();
        if (!inPlexAsWell) StillInPlex = [.. StillInPlex, title];
        Imports = Imports.Where(i => i.IsMovie != title.IsMovie || i.TitleId != title.Id).ToList();
        if (!withFiles) return;
        foreach (var file in FilesOf(title)) DeleteFile(file);
        // Whatever else is in the folder goes as well.
        if (MediaRoot is not null && Directory.Exists(ToLocal(title.Folder))) Directory.Delete(ToLocal(title.Folder), recursive: true);
    }

    public void RemoveSeasons(FakeTitle title, Func<int, int, bool> isRemoved)
    {
        foreach (var season in title.Seasons)
            foreach (var episode in season.OnDisk.Where(e => isRemoved(season.Number, e))) DeleteFile(title.EpisodeFile(season.Number, episode));
        var seasons = title.Seasons.Select(s =>
        {
            var left = s.OnDisk.Where(e => !isRemoved(s.Number, e)).ToList();
            return left.Count == s.OnDisk.Count ? s : s with { OnDisk = left, SizeBytes = left.Count == 0 ? 0 : s.FileBytes * left.Count };
        }).ToList();
        Titles = Titles.Select(t => t == title ? title with { Seasons = seasons, SizeBytes = seasons.Sum(s => s.SizeBytes) } : t).ToList();
    }

    /// <summary>The media server looks at its folders, and takes what is gone off its list.</summary>
    public void RefreshPlex() => StillInPlex = [];

    /// <summary>For what happens before each file that the torrent client deletes: it can take a while, or be refused.</summary>
    public Func<string, Task>? OnDelete { get; set; }

    /// <summary>The client forgets the torrent at once. It removes the files after that, one by one.</summary>
    public void RemoveTorrent(FakeTorrent torrent, bool withFiles)
    {
        Torrents = Torrents.Where(t => t != torrent).ToList();
        if (!withFiles) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            foreach (var path in torrent.Files.Select(file => $"{torrent.Folder}/{file.Path}"))
            {
                if (OnDelete is { } wait) await wait(ToLocal(path));
                if (MovesToTrash && File.Exists(ToLocal(path)))
                {
                    Directory.CreateDirectory($"{MediaRoot}/.Trash-1000/files");
                    File.Move(ToLocal(path), $"{MediaRoot}/.Trash-1000/files/{Path.GetFileName(path)}");
                }

                DeleteFile(path);
            }
        });
    }

    /// <summary>Everything of the same download goes with it.</summary>
    public void RemoveQueued(FakeQueued queued, bool block, bool fromClient)
    {
        Queue = Queue.Where(q => q.DownloadId != queued.DownloadId).ToList();
        if (!fromClient) Ignored.Add(queued.Title);
        if (block) Blocked.Add(queued.Title);
    }

    public void ForgetRequests(int mediaId) => Requests = Requests.Where(r => MediaIdOf(r.Title) != mediaId).ToList();

    public static int MediaIdOf(FakeTitle title) => (title.IsMovie ? 1000 : 5000) + title.Id;
}
