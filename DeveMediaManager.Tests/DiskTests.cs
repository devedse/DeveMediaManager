using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.FakeServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DeveMediaManager.Tests;

/// <summary>Finding the files of the services on this disk, and removing them without ever taking the wrong one.</summary>
[TestClass]
public class DiskTests
{
    private readonly string _root = Directory.CreateTempSubdirectory("DeveMediaManagerDisk").FullName;
    private readonly string _outside = Directory.CreateTempSubdirectory("DeveMediaManagerOutside").FullName;

    [TestCleanup]
    public void Clean()
    {
        Directory.Delete(_root, true);
        Directory.Delete(_outside, true);
    }

    private MediaDisk Disk => new(new ConfigurationBuilder().AddInMemoryCollection([new("MediaDirectory", _root)]).Build(), TimeProvider.System);

    private string Create(string name, int size = 100, string? root = null)
    {
        var path = $"{root ?? _root}/{name}";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private sealed class Log : IActivityLog
    {
        public long ActivityId => 1;
        public long Freed { get; private set; }
        public List<string> Lines { get; } = [];
        public Action? OnFirstLine { get; set; }

        public Task InfoAsync(string message, string? path = null, long? bytes = null) => Add(message, path);
        public Task InfoAsync(IEnumerable<ActivityLine> lines)
        {
            Lines.AddRange(lines.Select(line => $"{line.Message} {line.Path}"));
            return Task.CompletedTask;
        }

        public Task WarnAsync(string message, string? path = null, long? bytes = null) => Add(message, path);
        public Task ErrorAsync(string message, string? path = null, long? bytes = null) => Add(message, path);
        public void Summarize(string summary) => Lines.Add(summary);
        public Task FreedAsync(long bytes)
        {
            Freed += bytes;
            return Task.CompletedTask;
        }

        private Task Add(string message, string? path)
        {
            OnFirstLine?.Invoke();
            OnFirstLine = null;
            Lines.Add($"{message} {path}");
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task A_few_files_that_were_moved_are_not_a_folder_of_their_own()
    {
        foreach (var i in Enumerable.Range(0, 6)) Create($"torrents/films/title.{i}.mkv", 100 + i);
        foreach (var i in Enumerable.Range(0, 3)) Create($"usenet/finished/done.{i}.mkv", 200 + i);
        Create("keep/moved.mkv", 555);
        Create("keep/pack.1.mkv", 556);
        var known = Enumerable.Range(0, 6).Select(i => new PathMap.Sample($"/downloads/films/title.{i}.mkv", 100 + i)).ToList();
        var moved = new PathMap.Sample("/downloads/films/moved.mkv", 555);
        var pack = new PathMap.Sample("/downloads/films/Pack/pack.1.mkv", 556, 2);
        var usenet = new PathMap.Sample("/downloads/finished/done.1.mkv", 201);
        var map = PathMap.Find(await Disk.ScanAsync(CancellationToken.None), [.. known, moved, pack, usenet]);
        Assert.AreEqual($"{_root}/torrents/films/title.2.mkv", map.ToLocal("/downloads/films/title.2.mkv", mustBeCertain: true));
        Assert.IsNull(map.ToLocal(moved.Path, mustBeCertain: true), "it is no longer where the client has it");
        Assert.IsNull(map.ToLocal(pack.Path), "the folder of the torrent itself is not there");
        Assert.AreEqual($"{_root}/usenet/finished/done.1.mkv", map.ToLocal(usenet.Path, mustBeCertain: true), "this really is another folder");
    }

    [TestMethod]
    public async Task It_finds_out_what_each_service_calls_its_folders()
    {
        foreach (var i in Enumerable.Range(0, 5)) Create($"data/films/Title {i}/Title {i}.mkv", 100 + i);
        foreach (var i in Enumerable.Range(0, 3)) Create($"data/torrents/films/title.{i}.mkv", 100 + i);
        var scan = await Disk.ScanAsync(CancellationToken.None);
        var map = PathMap.Find(scan, Enumerable.Range(0, 5).Select(i => new PathMap.Sample($"/movies/Title {i}")));
        Assert.AreEqual($"{_root}/data/films/Title 3", map.ToLocal("/movies/Title 3"));
        Assert.AreEqual($"{_root}/data/films/Title 3/Title 3.mkv", map.ToLocal("/movies/Title 3/Title 3.mkv"));
        Assert.IsNull(map.ToLocal("/movies/Title 9"), "it isn't there");
        Assert.IsNull(map.ToLocal("/movies2/Title 3"), "only whole names count");
        Assert.AreEqual($"{_root}/data/films/Title 3", PathMap.Find(scan, [new(@"D:\Films\Title 3")]).ToLocal(@"D:\Films\Title 3"), "also for a service on Windows");

        var torrents = PathMap.Find(scan, Enumerable.Range(0, 3).Select(i => new PathMap.Sample($"/downloads/films/title.{i}.mkv", 100 + i)));
        Assert.AreEqual($"{_root}/data/torrents/films/title.1.mkv", torrents.ToLocal("/downloads/films/title.1.mkv"));
        Assert.IsNull(PathMap.Find(scan, [new("/downloads/films/title.1.mkv", 555)]).ToLocal("/downloads/films/title.1.mkv"), "another size is another file");
    }

    [TestMethod]
    public async Task Two_folders_that_fit_equally_well_are_not_certain()
    {
        foreach (var folder in new[] { "one", "two" }) Create($"{folder}/Title/Title.mkv");
        var scan = await Disk.ScanAsync(CancellationToken.None);
        var map = PathMap.Find(scan, [new("/movies/Title")]);
        Assert.IsNull(map.ToLocal("/movies/Title", mustBeCertain: true));
        var chosen = PathMap.Find(scan, [new("/movies/Title")], [new PathMap.Folder("/movies", $"{_root}/two", 0, true)]);
        Assert.AreEqual($"{_root}/two/Title", chosen.ToLocal("/movies/Title", mustBeCertain: true));
    }

    [TestMethod]
    public async Task A_scan_knows_which_names_are_the_same_file()
    {
        var file = Create("a/file.mkv", 500);
        Directory.CreateDirectory($"{_root}/b");
        File.CreateHardLink($"{_root}/b/link.mkv", file);
        File.CreateHardLink($"{_outside}/hidden.mkv", Create("a/other.mkv", 700));
        File.CreateSymbolicLink($"{_root}/b/symbolic.mkv", file);
        Directory.CreateSymbolicLink($"{_root}/c", _outside);
        Create("#recycle/deleted.mkv");
        var scan = await Disk.ScanAsync(CancellationToken.None);
        CollectionAssert.AreEquivalent(new[] { "a/file.mkv", "a/other.mkv", "b/link.mkv" }, scan.Files.Select(f => f.Path[(_root.Length + 1)..]).ToList());
        Assert.AreEqual(2, scan.LinksOf(scan.Find(file)!).Count);
        Assert.AreEqual(0, DiskScan.BytesFreedBy(scan.FilesIn($"{_root}/a")), "both files still have another name");
        Assert.AreEqual(500, DiskScan.BytesFreedBy(scan.Files));
    }

    [TestMethod]
    public async Task What_points_to_a_file_is_known_but_is_not_a_file()
    {
        var file = Create("downloads/Title/a.mkv", 500);
        Directory.CreateDirectory($"{_root}/library/Title");
        File.CreateSymbolicLink($"{_root}/library/Title/absolute.mkv", file);
        File.CreateSymbolicLink($"{_root}/library/Title/relative.mkv", "../../downloads/Title/a.mkv");
        File.CreateSymbolicLink($"{_root}/library/Title/of another container.mkv", "/somewhere/Title/a.mkv");
        File.CreateSymbolicLink($"{_root}/library/Title/of something else.mkv", "/somewhere/Other/a.mkv");
        Directory.CreateSymbolicLink($"{_root}/library/whole folder", $"{_root}/downloads/Title");
        var scan = await Disk.ScanAsync(CancellationToken.None);
        Assert.AreEqual(1, scan.Files.Count);
        CollectionAssert.AreEquivalent(new[] { ("absolute.mkv", true), ("relative.mkv", true), ("of another container.mkv", true), ("whole folder", false) }, scan.SymbolicLinksTo(file).Select(l => (Path.GetFileName(l.Path), l.IsDirect)).ToList());
        Assert.IsTrue(scan.IsSymbolicLink($"{_root}/library/Title/absolute.mkv") && !scan.IsSymbolicLink(file));
    }

    [TestMethod]
    public void A_file_that_is_not_there_is_no_problem()
    {
        Assert.IsNull(FileFacts.Read($"{_root}/nothing.mkv"));
        Assert.IsNull(FileFacts.Read($"{Create("a.mkv")}/below-a-file.mkv"));
        Assert.IsNull(FileFacts.Read(_root), "a folder is not a file");
    }

    [TestMethod]
    public async Task What_is_only_a_link_in_a_folder_stays_with_the_folder()
    {
        var file = Create("folder/a.mkv");
        var outside = Create("precious.mkv", root: _outside);
        File.CreateSymbolicLink($"{_root}/folder/link.mkv", outside);
        Directory.CreateSymbolicLink($"{_root}/folder/links", _outside);
        await new FileRemover(Disk).RemoveAsync($"{_root}/folder", [new DiskFile(file, "", FileFacts.Read(file)!.Value).ToFound()], "nothing needs it", new Log());
        Assert.IsFalse(File.Exists(file));
        Assert.IsTrue(File.Exists(outside) && new FileInfo($"{_root}/folder/link.mkv").LinkTarget is not null, "what isn't known stays, and so does the folder");
    }

    [TestMethod]
    public async Task Only_files_inside_the_media_folder_can_be_removed()
    {
        var disk = Disk;
        var remover = new FileRemover(disk);
        var outside = Create("precious.mkv", root: _outside);
        Directory.CreateSymbolicLink($"{_root}/link", _outside);
        FoundFile Found(string path) => new DiskFile(path, "", FileFacts.Read(path)!.Value).ToFound();
        async Task Refused(string path, params FoundFile[] files) => await Assert.ThrowsExactlyAsync<DiskException>(() => remover.RemoveAsync(path, files, "test", new Log()));

        await Refused(outside, Found(outside));
        await Refused($"{_root}/link", Found($"{_root}/link/precious.mkv"));
        await Refused($"{_root}/link/precious.mkv", Found($"{_root}/link/precious.mkv"));
        await Refused($"{_root}/../{Path.GetFileName(_outside)}/precious.mkv", Found(outside));
        await Refused(_root);
        var inside = Create("folder/a.mkv");
        await Refused($"{_root}/folder", Found(inside), Found(outside));
        await Refused($"{_root}/fold", Found(inside));
        Assert.IsTrue(File.Exists(outside) && File.Exists(inside));

        var log = new Log();
        Assert.AreEqual(100, await remover.RemoveAsync($"{_root}/folder", [Found(inside)], "nothing needs it", log));
        Assert.IsFalse(Directory.Exists($"{_root}/folder"));
        Assert.AreEqual(100, log.Freed);
        StringAssert.Contains(log.Lines.Single(), inside);
        Assert.IsTrue(Directory.Exists(_root));
    }

    [TestMethod]
    public void A_link_never_takes_the_place_of_a_file_when_it_can_not_be_made()
    {
        var file = Create("a.mkv", 10);
        var known = new DiskFile(file, "", FileFacts.Read(file)!.Value).ToFound();
        Assert.ThrowsExactly<DiskException>(() => new FileRemover(Disk).ReplaceWithLink(known, new FoundFile { Path = $"{_root}/gone.mkv", FileId = known.FileId, SizeBytes = known.SizeBytes, ChangedAt = known.ChangedAt }));
        Assert.AreEqual(10, new FileInfo(file).Length);
        Assert.AreEqual(1, Directory.GetFiles(_root).Length);
    }

    /// <summary>They were the same when they were compared, and one of them is another file by now.</summary>
    [TestMethod]
    [DataRow("a.mkv")]
    [DataRow("b.mkv")]
    public void A_copy_that_is_no_longer_a_copy_stays(string changed)
    {
        var files = new[] { "a.mkv", "b.mkv" }.Select(name => new DiskFile(Create(name, 10), "", FileFacts.Read($"{_root}/{name}")!.Value).ToFound()).ToList();
        File.WriteAllText($"{_root}/new", "a different movie");
        File.Move($"{_root}/new", $"{_root}/{changed}", overwrite: true);
        StringAssert.Contains(Assert.ThrowsExactly<DiskException>(() => new FileRemover(Disk).ReplaceWithLink(files[1], files[0])).Message, "changed since they were compared, so it stays as it is");
        Assert.AreEqual("a different movie", File.ReadAllText($"{_root}/{changed}"));
        CollectionAssert.AreEquivalent(new[] { $"{_root}/a.mkv", $"{_root}/b.mkv" }, Directory.GetFiles(_root), "no link stays behind");
        Assert.AreNotEqual(FileFacts.Read($"{_root}/a.mkv")!.Value.FileId, FileFacts.Read($"{_root}/b.mkv")!.Value.FileId);
    }

    [TestMethod]
    public async Task A_folder_that_becomes_a_link_halfway_keeps_what_is_at_the_other_end()
    {
        var files = new[] { "box/a.mkv", "box/b.mkv" }.Select(name => new DiskFile(Create(name), "", FileFacts.Read($"{_root}/{name}")!.Value).ToFound()).ToList();
        var precious = Create("b.mkv", root: _outside);
        var log = new Log
        {
            OnFirstLine = () =>
            {
                Directory.Move($"{_root}/box", $"{_root}/old");
                Directory.CreateSymbolicLink($"{_root}/box", _outside);
            }
        };
        await Assert.ThrowsExactlyAsync<DiskException>(() => new FileRemover(Disk).RemoveAsync($"{_root}/box", files, "nothing needs it", log));
        Assert.IsTrue(File.Exists(precious));
        Assert.AreEqual((100L, true), (log.Freed, File.Exists($"{_root}/old/b.mkv")), "it says what did go");
    }

    [TestMethod]
    public async Task A_folder_that_someone_chose_wins_from_one_that_was_found()
    {
        // The folder was found by the name of what is in it, in an old copy.
        Create("archive/movies/Cloud/Cloud.mkv");
        Create("real/movies/Something/Something.mkv");
        var scan = await Disk.ScanAsync(CancellationToken.None);
        PathMap.Sample[] known = [new("/downloads/movies/Cloud/Cloud.mkv", 100, 2)];
        Assert.AreEqual($"{_root}/archive/movies/Cloud", PathMap.Find(scan, known).ToLocal("/downloads/movies/Cloud"));
        var map = PathMap.Find(scan, known, [new PathMap.Folder("/downloads", $"{_root}/real", 0, true)]);
        Assert.IsNull(map.ToLocal("/downloads/movies/Cloud"), "it isn't where someone said that everything is");
        Assert.AreEqual($"{_root}/real/movies/Something", map.ToLocal("/downloads/movies/Something"));
    }

    [TestMethod]
    public async Task An_empty_folder_counts_as_not_connected()
    {
        Assert.IsFalse(Disk.IsThere);
        await Assert.ThrowsExactlyAsync<DiskException>(() => Disk.ScanAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task The_folders_can_be_seen_and_changed()
    {
        await using var app = await TestApp.StartAsync(withFiles: true);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "nzbget", "qbittorrent", "tautulli");
        await app.SyncAsync();
        var folders = (await client.GetFromJsonAsync<FolderEndpoints.FoldersDto>("/api/folders", TestApp.Json))!;
        Assert.AreEqual((true, true), (folders.IsThere, folders.CanWrite));
        Assert.IsTrue(folders.TotalBytes > 0);
        CollectionAssert.AreEqual(new[] { "radarr", "sonarr", "plex", "nzbget", "qbittorrent" }, folders.Services.Select(s => s.Type).ToList(), "Tautulli has no files");
        void Expect(string type, string service, string here) => Assert.IsTrue(folders.Services.Single(s => s.Type == type).Folders.Any(f => f.IsCertain && f.Here == $"{app.MediaDirectory}{here}" && f.Service == service), string.Join(", ", folders.Services.Single(s => s.Type == type).Folders));
        Expect("radarr", "/media", "/library");
        Expect("qbittorrent", "/downloads", "/torrents");
        Expect("nzbget", "/downloads", "/usenet");

        var id = folders.Services[0].Id;
        async Task Save(HttpStatusCode expected, string service, string here) => Assert.AreEqual(expected, (await client.PutAsJsonAsync($"/api/folders/{id}", new[] { new { service, here } })).StatusCode);
        await Save(HttpStatusCode.BadRequest, "/media", "/etc");
        await Save(HttpStatusCode.BadRequest, "/media", $"{app.MediaDirectory}/nothing");
        await Save(HttpStatusCode.BadRequest, "", $"{app.MediaDirectory}/library");
        await Save(HttpStatusCode.NoContent, "/media", $"{app.MediaDirectory}/library");
        Assert.IsTrue((await client.GetFromJsonAsync<FolderEndpoints.FoldersDto>("/api/folders", TestApp.Json))!.Services[0].Folders[0].IsChosen);
        var change = await app.QueryAsync(db => db.Activities.OrderBy(a => a.Id).LastAsync());
        Assert.AreEqual(("Change the folders of radarr", "demo", $"/media is {app.MediaDirectory}/library"), (change.Title, change.TriggeredBy, change.Summary));
    }

    [TestMethod]
    public async Task The_overview_knows_what_came_back_and_what_still_can()
    {
        await using var app = await TestApp.StartAsync(withFiles: true);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        await app.SyncAsync();
        var leftovers = await app.QueryAsync(db => db.Leftovers.ToListAsync());
        var before = (await client.GetFromJsonAsync<Removal.SpaceEndpoints.SpaceDto>("/api/space", TestApp.Json))!;
        var ready = before.Ready.Single(r => r.Feature == "leftovers");
        Assert.AreEqual((leftovers.Count(l => l.CanGo), leftovers.Where(l => l.CanGo).Sum(l => l.FreesBytes), false), (ready.Count, ready.Bytes, ready.IsAuto));
        Assert.AreEqual(0, before.FreedBytes);

        var one = leftovers.First(l => l.CanGo);
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(one) })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        var after = (await client.GetFromJsonAsync<Removal.SpaceEndpoints.SpaceDto>("/api/space", TestApp.Json))!;
        Assert.AreEqual((one.FreesBytes, ActivityKind.Leftovers, one.FreesBytes), (after.FreedBytes, after.Freed.Single().Kind, after.Freed.Single().Bytes));

        // "Auto" would say that nobody has to do anything, and that is only true when none of them wait for someone.
        var trackers = await app.QueryAsync(db => db.Torrents.Where(t => t.Use == TorrentUse.NoLongerNeeded && t.Tracker != null).Select(t => t.Tracker!).Distinct().ToListAsync());
        Assert.IsGreaterThan(1, trackers.Count);
        async Task<(bool IsAuto, bool HasAny)> SetAsync(RemovalMode first, RemovalMode second)
        {
            await app.ChangeAsync(async db =>
            {
                await db.TrackerRules.ExecuteDeleteAsync();
                db.TrackerRules.AddRange(new TrackerRule { Tracker = trackers[0], Mode = first }, new TrackerRule { Tracker = trackers[1], Mode = second });
                await db.Torrents.ExecuteUpdateAsync(set => set.SetProperty(t => t.CanGo, t => t.Use == TorrentUse.NoLongerNeeded && (t.Tracker == trackers[0] || t.Tracker == trackers[1])));
            });
            var torrents = (await client.GetFromJsonAsync<Removal.SpaceEndpoints.SpaceDto>("/api/space", TestApp.Json))!.Ready.Single(r => r.Feature == "torrents");
            return (torrents.IsAuto, torrents.Count > 0);
        }

        Assert.AreEqual((false, true), await SetAsync(RemovalMode.Manual, RemovalMode.Manual));
        Assert.AreEqual((false, true), await SetAsync(RemovalMode.Auto, RemovalMode.Manual));
        Assert.AreEqual((true, true), await SetAsync(RemovalMode.Auto, RemovalMode.Auto));
    }

    [TestMethod]
    public async Task Existing_settings_stay_when_the_app_is_updated()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        // A row from before there was Manual and Auto.
        await app.ChangeAsync(db => db.Database.ExecuteSqlRawAsync("INSERT INTO FeatureSettings (\"Key\", Enabled, MinimumPercent) VALUES ('leftovers', 1, 5)"));
        var features = (await client.GetFromJsonAsync<List<Features.FeatureEndpoints.FeatureDto>>("/api/features", TestApp.Json))!;
        Assert.AreEqual(RemovalMode.Manual, features.Single(f => f.Key == "leftovers").Mode);
        Assert.IsTrue(features.All(f => f.Mode is null or RemovalMode.Manual));
    }
}
