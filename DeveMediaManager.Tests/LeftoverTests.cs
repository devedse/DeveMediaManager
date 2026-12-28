using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

/// <summary>What stayed behind in the folders of the download clients.</summary>
[TestClass]
public class LeftoverTests
{
    private const long Gigabyte = 1L << 30;

    private static Task<(TestApp App, HttpClient Client)> StartAsync(bool withFiles = true, params string[] services) => StartAsync(null, withFiles, services);

    private static async Task<(TestApp App, HttpClient Client)> StartAsync(Action<FakeLibrary>? prepare, bool withFiles = true, params string[] services)
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        prepare?.Invoke(fakes);
        var app = await TestApp.StartAsync(fakes, withFiles);
        var client = await app.LoginAsync();
        await app.AddServicesAsync(services.Length > 0 ? services : ["radarr", "sonarr", "plex", "nzbget", "qbittorrent"]);
        await app.SyncAsync();
        return (app, client);
    }

    private static Task<List<Leftover>> FoundAsync(TestApp app) => app.QueryAsync(db => db.Leftovers.AsNoTracking().OrderBy(l => l.Path).ToListAsync());

    private static string Describe(IEnumerable<Leftover> found) => string.Join("\n", found.Select(l => $"{l.Path} {l.Reason} go={l.CanGo}: {l.Explanation}"));

    [TestMethod]
    public async Task It_finds_everything_that_was_left_behind_and_says_why()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var found = await FoundAsync(app);
        var expected = app.Fakes.Usenet.Where(d => d.Files.Count > 0).Select(d => app.Fakes.ToLocal($"/downloads/completed/{d.Category}/{d.Name}")).Concat(app.Fakes.Orphans.Select(o => app.Fakes.ToLocal(o.Folder))).Order().ToList();
        CollectionAssert.AreEqual(expected, found.Select(l => l.Path).ToList(), Describe(found));

        Leftover Named(string name) => found.Single(l => l.Name == name);
        var fake = Named("Glass.Expedition.2026.2160p.WEB");
        Assert.AreEqual((LeftoverReason.Suspicious, true, 501), (fake.Reason, fake.CanGo, fake.QueueId), Describe([fake]));
        Assert.AreEqual((LeftoverReason.NeverImported, false), (Named("Paper.Meridian.Extras.1080p.WEB").Reason, Named("Paper.Meridian.Extras.1080p.WEB").CanGo), "it may be the only copy");
        Assert.AreEqual(LeftoverReason.Unknown, Named("Hollow.Signal.S01.1080p.WEB").Reason);
        foreach (var name in new[] { "Velvet.Summit.1999.1080p", "Silver.Carousel.S02.720p" }) Assert.AreEqual((LeftoverReason.WithoutTorrent, false), (Named(name).Reason, Named(name).CanGo));
        foreach (var download in app.Fakes.Usenet.Where(d => d.Files.Count > 0 && d.Status.StartsWith("FAILURE"))) Assert.AreEqual(LeftoverReason.Failed, Named(download.Name).Reason);
        Assert.IsTrue(app.Fakes.Usenet.Where(d => d.Files.Count > 0 && d.Status == "FAILURE/PAR").All(d => Named(d.Name).Explanation == "Download failed: the files are damaged and could not be repaired."), "in words, not in codes");
        Assert.IsTrue(found.Any(l => l.Reason == LeftoverReason.Imported && l.CanGo), Describe(found));
        Assert.IsTrue(found.All(l => l.SizeBytes == l.Files.Sum(f => f.SizeBytes) && l.Explanation.Length > 10));
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task A_fake_is_removed_and_Radarr_looks_for_another_one()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var fake = (await FoundAsync(app)).Single(l => l.Reason == LeftoverReason.Suspicious);
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(fake) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover"));
        Assert.AreEqual((ActivityStatus.Succeeded, ActivityKind.Leftovers, fake.SizeBytes), (activity.Status, activity.Kind, activity.BytesFreed), activity.Summary);
        Assert.IsFalse(Directory.Exists(fake.Path));
        Assert.IsTrue(Directory.Exists(Path.GetDirectoryName(fake.Path)), "the folder of the client itself stays");
        CollectionAssert.AreEqual(new[] { fake.Name }, app.Fakes.Blocked);
        Assert.AreEqual(0, app.Fakes.Queue.Count);
        Assert.IsTrue(activity.Steps.Any(s => s.Path == fake.Files.Single().Path && s.Bytes == fake.SizeBytes));
        Assert.IsFalse((await FoundAsync(app)).Any(l => l.Path == fake.Path), "it is off the list right away");
    }

    [TestMethod]
    public async Task What_became_busy_while_it_waited_for_its_turn_stays()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var failed = (await FoundAsync(app)).First(l => l.Reason == LeftoverReason.Failed);
        app.Fakes.Queue.Add(new FakeQueued(803, true, app.Fakes.Usenet.Single(d => d.Name == failed.Name).DownloadId.ToUpperInvariant(), failed.Name, "/somewhere/else", null));
        await app.Services.GetRequiredService<JobQueue>().AddAsync([LeftoverCheck.CreateJob(failed, false, "demo", "by-hand")], CancellationToken.None);
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover"));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "Not removed. Waiting to be imported.");
        Assert.IsTrue(failed.Files.All(f => File.Exists(f.Path)));
    }

    [TestMethod]
    public async Task A_torrent_with_another_name_than_its_folder_is_not_left_behind()
    {
        // qBittorrent lets someone rename a torrent, and calls files that aren't finished something else.
        await using var app = await TestApp.StartAsync(withFiles: true);
        await app.LoginAsync();
        var torrent = app.Fakes.Torrents.First(t => t.Progress >= 1);
        app.Fakes.Torrents[app.Fakes.Torrents.IndexOf(torrent)] = torrent with { Name = "What I call it", Progress = 0.5, State = "stoppedDL", Hash = torrent.Hash };
        foreach (var file in torrent.Files) File.Move(app.Fakes.ToLocal($"{torrent.Folder}/{file.Path}"), $"{app.Fakes.ToLocal($"{torrent.Folder}/{file.Path}")}.!qB");
        await app.AddServicesAsync("radarr", "sonarr", "qbittorrent");
        await app.SyncAsync();
        var found = await FoundAsync(app);
        Assert.IsTrue(found.Any(l => l.Reason == LeftoverReason.WithoutTorrent));
        Assert.IsFalse(found.Any(l => l.Path == app.Fakes.ToLocal($"{torrent.Folder}/{torrent.Name}")), Describe(found));
    }

    [TestMethod]
    public async Task A_program_is_only_a_fake_when_Radarr_or_Sonarr_asked_for_it()
    {
        var (app, _) = await StartAsync(fakes =>
        {
            FakeUsenetDownload Download(string name, params FakeTorrentFile[] files) => new(fakes.Usenet.Count + 1, name, "movies", Gigabyte, "SUCCESS/ALL", DateTime.UtcNow.AddDays(-20)) { Files = files };
            fakes.Usenet.Add(Download("Asked.For", new FakeTorrentFile("Asked.For.exe", Gigabyte)));
            // Radarr waits for the first of these. The other one can still be something that someone wanted.
            foreach (var name in new[] { "Asked.For.And.Waiting", "Asked.For.Lately" }) fakes.Usenet.Add(Download(name, new FakeTorrentFile($"{name}.exe", Gigabyte)) with { FinishedAt = DateTime.UtcNow.AddDays(-2) });
            fakes.Queue.Add(new FakeQueued(803, true, fakes.Usenet[^2].DownloadId.ToUpperInvariant(), fakes.Usenet[^2].Name, "/downloads/completed/movies/Asked.For.And.Waiting", "No files found are eligible for import"));
            fakes.Usenet.Add(Download("By.Hand", new FakeTorrentFile("setup.exe", Gigabyte)) with { IsByHand = true });
            fakes.Usenet.Add(Download("With.An.Advertisement", new FakeTorrentFile("With.An.Advertisement.mkv", Gigabyte), new FakeTorrentFile("Downloaded from www.example.com", 10)));
            var imported = Download("Imported", new FakeTorrentFile("codec.exe", 1000));
            fakes.Usenet.Add(imported);
            fakes.Imports.Add(new FakeImport(8001, true, 1, imported.DownloadId.ToUpperInvariant(), imported.Name, $"/downloads/completed/movies/Imported/Imported.mkv", DateTime.UtcNow.AddDays(-20)));
            fakes.Orphans.Add(("/downloads/movies/Old.Tool", [new("Old.Tool.exe", Gigabyte)]));
        });
        await using var disposing = app;
        var found = await FoundAsync(app);
        foreach (var (name, canGo) in new[] { ("Asked.For", true), ("Asked.For.And.Waiting", true), ("Asked.For.Lately", false) })
            Assert.AreEqual((LeftoverReason.Suspicious, canGo), (found.Single(l => l.Name == name).Reason, found.Single(l => l.Name == name).CanGo), Describe(found.Where(l => l.Name == name)));
        foreach (var (name, reason) in new[] { ("By.Hand", LeftoverReason.NeverImported), ("With.An.Advertisement", LeftoverReason.NeverImported), ("Imported", LeftoverReason.Imported), ("Old.Tool", LeftoverReason.WithoutTorrent) })
            Assert.AreEqual(reason, found.Single(l => l.Name == name).Reason, Describe(found.Where(l => l.Name == name)));
        StringAssert.Contains(found.Single(l => l.Name == "Old.Tool").Explanation, "Contains an executable: Old.Tool.exe.");
    }

    /// <summary>NZBGet unpacks into the folder where it ends up, while the download is still in its queue.</summary>
    [TestMethod]
    public async Task What_the_client_still_works_on_is_busy()
    {
        var (app, client) = await StartAsync(fakes => fakes.Orphans.Add(("/downloads/completed/tv/Winter.Tide.S03.1080p.WEB", [new("Winter.Tide.S03E01.mkv", Gigabyte)])));
        await using var disposing = app;
        var found = (await FoundAsync(app)).Single(l => l.Name == "Winter.Tide.S03.1080p.WEB");
        Assert.AreEqual((LeftoverReason.Busy, false, "Still downloading."), (found.Reason, found.CanGo, found.Explanation));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(found) })).StatusCode);
        Assert.IsTrue(Directory.Exists(found.Path));
    }

    /// <summary>When NZBGet has forgotten the download, only its folder or its name says that Radarr still waits for it.</summary>
    [TestMethod]
    public async Task What_Radarr_waits_for_is_recognized_by_its_folder_or_its_name()
    {
        var (app, _) = await StartAsync(fakes =>
        {
            foreach (var name in new[] { "Known.By.Folder", "Known.By.Name" }) fakes.Orphans.Add(($"/downloads/completed/movies/{name}", [new($"{name}.mkv", Gigabyte)]));
            fakes.Queue.Add(new FakeQueued(801, true, "ffff0001", "Another name", "/downloads/completed/movies/Known.By.Folder", null));
            fakes.Queue.Add(new FakeQueued(802, true, "ffff0002", "Known.By.Name", "/somewhere/else", null));
        });
        await using var disposing = app;
        var found = (await FoundAsync(app)).Where(l => l.Name.StartsWith("Known.By.")).ToList();
        Assert.AreEqual(2, found.Count);
        Assert.IsTrue(found.All(l => l is { Reason: LeftoverReason.Busy, Explanation: "Waiting to be imported." }), Describe(found));
    }

    [TestMethod]
    public async Task Another_download_with_the_same_number_is_not_refused()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var fake = (await FoundAsync(app)).Single(l => l.Reason == LeftoverReason.Suspicious);
        var index = app.Fakes.Queue.FindIndex(q => q.Id == fake.QueueId);
        app.Fakes.Queue[index] = app.Fakes.Queue[index] with { DownloadId = "ffff0009", Title = "Something.Good.1080p.WEB", OutputPath = "/downloads/completed/movies/Something.Good.1080p.WEB" };
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(fake) })).EnsureSuccessStatusCode();
        StringAssert.Contains((await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover")).Summary, "has changed since you selected it");
        Assert.IsTrue(Directory.Exists(fake.Path));

        // The page knows by now that Radarr doesn't wait for it, so this time it does go.
        fake = (await FoundAsync(app)).Single(l => l.Path == fake.Path);
        Assert.AreEqual((LeftoverReason.Suspicious, null), (fake.Reason, fake.QueueId));
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(fake) })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsFalse(Directory.Exists(fake.Path));
        Assert.AreEqual((0, 1), (app.Fakes.Blocked.Count, app.Fakes.Queue.Count(q => q.Title == "Something.Good.1080p.WEB")));
    }

    [TestMethod]
    public async Task What_Radarr_waits_for_is_busy_and_what_it_can_not_import_says_why()
    {
        var (app, _) = await StartAsync(fakes =>
        {
            foreach (var (name, problem) in new[] { ("Waits", null), ("Is.Stuck", "Not an upgrade for the file that is there") })
            {
                var download = new FakeUsenetDownload(fakes.Usenet.Count + 1, name, "movies", Gigabyte, "SUCCESS/ALL", DateTime.UtcNow.AddDays(-20)) { Files = [new($"{name}.mkv", Gigabyte)] };
                fakes.Usenet.Add(download);
                fakes.Queue.Add(new FakeQueued(700 + download.Id, true, download.DownloadId.ToUpperInvariant(), name, $"/downloads/completed/movies/{name}", problem));
            }
        });
        await using var disposing = app;
        var found = await FoundAsync(app);
        Assert.AreEqual((LeftoverReason.Busy, false), (found.Single(l => l.Name == "Waits").Reason, found.Single(l => l.Name == "Waits").CanGo));
        var stuck = found.Single(l => l.Name == "Is.Stuck");
        Assert.AreEqual((LeftoverReason.NeverImported, false, true), (stuck.Reason, stuck.CanGo, stuck.QueueId is not null), Describe([stuck]));
        StringAssert.Contains(stuck.Explanation, "Not an upgrade for the file that is there");
    }

    [TestMethod]
    public async Task Downloading_it_a_second_time_says_nothing_about_the_first()
    {
        var (app, _) = await StartAsync(fakes =>
        {
            var first = new FakeUsenetDownload(fakes.Usenet.Count + 1, "Twice", "movies", Gigabyte, "SUCCESS/ALL", DateTime.UtcNow.AddDays(-20)) { Files = [new("Twice.mkv", Gigabyte)] };
            fakes.Usenet.AddRange([first, first with { Id = first.Id + 1, Status = "DELETED/DUPE", FinishedAt = DateTime.UtcNow.AddDays(-10), Files = [] }]);
        });
        await using var disposing = app;
        var twice = (await FoundAsync(app)).Single(l => l.Name == "Twice");
        Assert.AreEqual((LeftoverReason.NeverImported, false), (twice.Reason, twice.CanGo), Describe([twice]));
    }

    [TestMethod]
    public async Task What_was_only_imported_for_a_part_stays_and_says_what_is_missing()
    {
        var (app, _) = await StartAsync(fakes =>
        {
            var download = new FakeUsenetDownload(fakes.Usenet.Count + 1, "Half.Done.S01", "tv", 2 * Gigabyte, "SUCCESS/ALL", DateTime.UtcNow.AddDays(-20)) { Files = [new("Half.Done.S01E01.mkv", Gigabyte), new("Half.Done.S01E02.mkv", Gigabyte)] };
            fakes.Usenet.Add(download);
            fakes.Imports.Add(new FakeImport(8003, false, 1, download.DownloadId.ToUpperInvariant(), download.Name, "/downloads/completed/tv/Half.Done.S01/Half.Done.S01E01.mkv", DateTime.UtcNow.AddDays(-20)));
        });
        await using var disposing = app;
        var half = (await FoundAsync(app)).Single(l => l.Name == "Half.Done.S01");
        Assert.AreEqual((LeftoverReason.NeverImported, false, "Only partly imported. Half.Done.S01E02.mkv was never imported."), (half.Reason, half.CanGo, half.Explanation));
    }

    [TestMethod]
    public async Task What_came_from_a_torrent_that_no_client_has_is_not_called_imported()
    {
        // Someone who also has another torrent client, that isn't connected here.
        var (app, _) = await StartAsync(fakes =>
        {
            fakes.Orphans.Add(("/downloads/completed/movies/Elsewhere", [new("Elsewhere.mkv", Gigabyte)]));
            fakes.Imports.Add(new FakeImport(8002, true, 1, "0123456789ABCDEF0123456789ABCDEF01234567", "Elsewhere", "/downloads/completed/movies/Elsewhere/Elsewhere.mkv", DateTime.UtcNow.AddDays(-20)));
        });
        await using var disposing = app;
        var elsewhere = (await FoundAsync(app)).Single(l => l.Name == "Elsewhere");
        Assert.AreEqual((LeftoverReason.Unknown, false), (elsewhere.Reason, elsewhere.CanGo), Describe([elsewhere]));
        StringAssert.Contains(elsewhere.Explanation, "Downloaded as a torrent");
    }

    /// <summary>What was unpacked from a torrent is not a part of it, so it is still there when the torrent is gone.</summary>
    [TestMethod]
    public async Task What_the_library_has_as_well_says_so_and_frees_nothing()
    {
        FakeTitle[] movies = [];
        var (app, client) = await StartAsync(fakes =>
        {
            movies = [.. fakes.Titles.Where(t => t is { IsMovie: true, IsManaged: true } && fakes.Torrents.All(torrent => torrent.Files.All(file => file.LibraryPath != t.MovieFile))).Take(2)];
            fakes.Orphans.Add(("/downloads/movies/Unpacked", [new("unpacked.mkv", movies[0].SizeBytes, movies[0].MovieFile)]));
            fakes.Orphans.Add(("/downloads/movies/Both", [new("one.mkv", movies[0].SizeBytes, movies[0].MovieFile), new("two.mkv", movies[1].SizeBytes, movies[1].MovieFile)]));
            fakes.Orphans.Add(("/downloads/movies/Partly", [new("one.mkv", movies[1].SizeBytes, movies[1].MovieFile), new("extra.mkv", Gigabyte), new("notes.txt", 100)]));
            fakes.Imports.Add(new FakeImport(8003, true, movies[0].Id, "0123456789ABCDEF0123456789ABCDEF01234567", "Unpacked", "/downloads/movies/Unpacked/unpacked.mkv", DateTime.UtcNow.AddDays(-20)));
        });
        await using var disposing = app;
        var found = await FoundAsync(app);
        Leftover Named(string name) => found.Single(l => l.Name == name);
        var unpacked = Named("Unpacked");
        Assert.AreEqual(($"Also in your library: {movies[0].Title} is hardlinked to the same file, so this one takes up no extra space. The torrent is no longer in qbittorrent.", 0L), (unpacked.Explanation, unpacked.FreesBytes));
        StringAssert.StartsWith(unpacked.Files.Single().UsedAt, $"{app.MediaDirectory}/library/", "and not the other leftover with the same file");
        Assert.AreEqual(($"Also in your library: {movies[0].Title} and {movies[1].Title} are hardlinked to the same files, so these take up no extra space. qbittorrent has no torrent for this folder.", 0L), (Named("Both").Explanation, Named("Both").FreesBytes));
        Assert.AreEqual(($"Partly in your library: {movies[1].Title} is hardlinked to 1 of the 3 files. Your library doesn't use the other 2. qbittorrent has no torrent for this folder.", Gigabyte + 100), (Named("Partly").Explanation, Named("Partly").FreesBytes));

        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(unpacked) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover"));
        Assert.AreEqual((ActivityStatus.Succeeded, 0L, $"Removed, but no space was freed. {unpacked.Explanation}"), (activity.Status, activity.BytesFreed, activity.Summary));
        Assert.IsFalse(Directory.Exists(unpacked.Path));
        Assert.IsTrue(File.Exists(app.Fakes.ToLocal(movies[0].MovieFile)), "the library keeps its own name for it");
    }

    /// <summary>Whether it is a whole movie or only what was around it decides whether someone wants to keep it.</summary>
    [TestMethod]
    public async Task What_the_library_does_not_have_says_what_is_in_it()
    {
        var (app, _) = await StartAsync(fakes =>
        {
            void Add(string name, params FakeTorrentFile[] files) => fakes.Orphans.Add(($"/downloads/movies/{name}", files));
            Add("Replaced", new FakeTorrentFile("replaced.mkv", 2 * Gigabyte), new("replaced.nfo", 100));
            Add("Samples", new FakeTorrentFile("Sample/one-sample.mkv", 50 << 20), new("one.nfo", 100));
            Add("Packed", [.. Enumerable.Range(0, 3).Select(i => new FakeTorrentFile($"packed.r{i:00}", 1 << 20)), new("packed.rar", 1 << 20), new("packed.s00", 1 << 20), new("packed.nfo", 100)]);
            Add("Music", new FakeTorrentFile("one.flac", 30 << 20), new("two.flac", 30 << 20), new("cover.jpg", 1000));
            Add("Single", new FakeTorrentFile("setup.iso.txt", 1000));
            Add("Empty");
            fakes.Imports.Add(new FakeImport(8004, true, 1, "0123456789ABCDEF0123456789ABCDEF01234568", "Replaced", "/downloads/movies/Replaced/replaced.mkv", new DateTime(2026, 3, 9, 12, 0, 0, DateTimeKind.Utc)));
        });
        await using var disposing = app;
        var found = await FoundAsync(app);
        foreach (var (name, text) in new[]
        {
            ("Replaced", "Imported on 9 Mar 2026, but your library no longer uses these files. Contains 1 video (2.0 GB). The torrent is no longer in qbittorrent."),
            ("Samples", "Your library doesn't use these files. Contains only a sample or extra (50 MB), not a movie or episode. qbittorrent has no torrent for this folder."),
            ("Packed", "Your library doesn't use these files. Contains no video, but 5 RAR files (5 MB). qbittorrent has no torrent for this folder."),
            ("Music", "Your library doesn't use these files. Contains no video, only 3 other files (mostly .flac). qbittorrent has no torrent for this folder."),
            ("Single", "Your library doesn't use this file. Contains no video, only 1 other file (.txt). qbittorrent has no torrent for this folder."),
            ("Empty", "This folder is empty. qbittorrent has no torrent for this folder."),
            ("Silver.Carousel.S02.720p", "Your library doesn't use these files. Contains 2 videos (2.0 GB). qbittorrent has no torrent for this folder."),
            ("Hollow.Signal.S01.1080p.WEB", "Your library doesn't use these files. Contains 2 videos (4.0 GB). nzbget, Radarr and Sonarr have no record of this download."),
            ("Paper.Meridian.Extras.1080p.WEB", "Downloaded, but no import found in the history of Radarr or Sonarr. Your library doesn't use this file. Contains 1 video (6.0 GB)."),
        }) Assert.AreEqual(text, found.SingleOrDefault(l => l.Name == name)?.Explanation, Describe(found));
    }

    /// <summary>The same download in two folders, such as for two trackers.</summary>
    [TestMethod]
    public async Task What_is_also_in_another_place_says_where()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        string Place(string path) => $"{app.MediaDirectory}/torrents/movies/{path}";
        var outside = Directory.CreateTempSubdirectory("devemediamanager-outside-").FullName;
        foreach (var name in new[] { "First", "Second", "Outside" }) Directory.CreateDirectory(Place(name));
        await File.WriteAllTextAsync(Place("First/same.mkv"), "The same");
        await File.WriteAllTextAsync(Place("Outside/same.mkv"), "Something else");
        foreach (var name in new[] { "First", "Outside" }) File.SetLastWriteTimeUtc(Place($"{name}/same.mkv"), DateTime.UtcNow.AddDays(-20));
        File.CreateHardLink(Place("Second/same.mkv"), Place("First/same.mkv"));
        File.CreateHardLink($"{outside}/same.mkv", Place("Outside/same.mkv"));
        foreach (var name in new[] { "First", "Second", "Outside" }) Directory.SetLastWriteTimeUtc(Place(name), DateTime.UtcNow.AddDays(-20));
        await app.SyncAsync();
        var found = await FoundAsync(app);
        Leftover Named(string name) => found.Single(l => l.Name == name);
        Assert.AreEqual($"Your library doesn't use this file. The same file is also in {Place("Second")} (hardlinked), so this one takes up no extra space. qbittorrent has no torrent for this folder.", Named("First").Explanation);
        Assert.AreEqual("Your library doesn't use this file. It is also hardlinked outside the media folder. qbittorrent has no torrent for this folder.", Named("Outside").Explanation);

        // With both of them at once, the last one is the only one that is left. So that one stays, until someone sees that it frees up space now.
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(Named("First")), TestApp.Chosen(Named("Second")) })).EnsureSuccessStatusCode();
        var activities = (await app.FinishJobsAsync()).Where(a => a.Title.StartsWith("Remove the leftover")).ToList();
        CollectionAssert.AreEquivalent(new[] { ActivityStatus.Succeeded, ActivityStatus.Failed }, activities.Select(a => a.Status).ToList(), string.Join("\n", activities.Select(a => a.Summary)));
        Assert.AreEqual(1, new[] { "First", "Second" }.Count(name => File.Exists(Place($"{name}/same.mkv"))));
        Directory.Delete(outside, true);
    }

    /// <summary>A torrent that is still uploaded, with files in its folder that it doesn't have.</summary>
    [TestMethod]
    public async Task What_a_torrent_does_not_have_is_found_in_its_folder_as_well()
    {
        FakeTorrent Make(string name, double progress = 1) => new(name, "/downloads/movies", "radarr", "tracker.extras.example", 3 * Gigabyte, progress, progress < 1 ? "downloading" : "stalledUP", DateTime.UtcNow.AddDays(-30), 1)
            { Files = [new($"{name}/{name}.rar", Gigabyte), new($"{name}/Subs/english.srt", 1000), new($"{name}/Subs/Deep/dutch.srt", 1000)] };
        var (app, client) = await StartAsync(fakes =>
        {
            fakes.Torrents.AddRange([Make("Seeding"), Make("Not.Finished", 0.5), Make("Not.Complete"), Make("Waiting"), Make("Together"), Make("Together") with { Hash = "00000000000000000000000000000000000000cc", Progress = 0.2, State = "downloading" }]);
            fakes.Queue.Add(new FakeQueued(88, true, fakes.Torrents.Single(t => t.Name == "Waiting").Hash.ToUpperInvariant(), "Waiting", "/downloads/movies/Waiting", null));
        });
        await using var disposing = app;
        string Place(string path) => $"{app.MediaDirectory}/torrents/movies/{path}";
        void Create(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Place(path))!);
            File.WriteAllText(Place(path), path);
            File.SetLastWriteTimeUtc(Place(path), DateTime.UtcNow.AddDays(-20));
            for (var folder = Path.GetDirectoryName(Place(path))!; folder.Length > Place("").Length; folder = Path.GetDirectoryName(folder)!) Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-20));
        }

        var extras = new[] { "Seeding.mkv", "Subs/extra.srt", "Subs/Deep/setup.exe", "Seeding/again.mkv", "Seeding/and again/again.mkv", ".hidden.parts", "Seeding.r05.!qB" };
        foreach (var torrent in new[] { "Seeding", "Not.Finished", "Not.Complete", "Waiting", "Together" })
            foreach (var extra in extras) Create($"{torrent}/{extra}");
        File.Delete(Place("Not.Complete/Not.Complete.rar"));
        await app.SyncAsync();

        async Task<List<Leftover>> InFoldersAsync() => (await FoundAsync(app)).Where(l => l.Path.StartsWith(Place("")) && l.Path[Place("").Length..].Contains('/')).ToList();
        var found = await InFoldersAsync();
        string[] expected = ["Seeding", "Seeding.mkv", "Subs/Deep/setup.exe", "Subs/extra.srt"];
        CollectionAssert.AreEquivalent(expected.SelectMany(path => new[] { Place($"Seeding/{path}"), Place($"Waiting/{path}") }).ToList(), found.Select(l => l.Path).ToList(), Describe(found));
        foreach (var leftover in found)
        {
            var isWaiting = leftover.Path.StartsWith(Place("Waiting/"));
            Assert.AreEqual((isWaiting ? LeftoverReason.Busy : LeftoverReason.WithoutTorrent, false), (leftover.Reason, leftover.CanGo), Describe([leftover]));
            StringAssert.StartsWith(leftover.Explanation, isWaiting ? "In the folder of the torrent Waiting, which is still waiting to be imported." : leftover.Name == "setup.exe" ? "Contains an executable: setup.exe. Your library doesn't use this file." : leftover.IsFolder ? "Your library doesn't use these files. Contains 2 videos" : "Your library doesn't use this file.");
            if (!isWaiting) StringAssert.Contains(leftover.Explanation, "In the folder of the torrent Seeding, but not part of that torrent.");
            Assert.AreEqual(!isWaiting && leftover.Path == Place("Seeding/Seeding.mkv") || leftover.Path == Place("Seeding/Seeding"), leftover.Explanation.EndsWith("probably unpacked from its RAR files."), Describe([leftover]));
        }

        // Only those go, also the folder that is called the same as the one it is in. The torrent keeps everything it has.
        (await client.PostAsJsonAsync("/api/leftovers/remove", found.Where(l => l.Reason == LeftoverReason.WithoutTorrent).Select(TestApp.Chosen))).EnsureSuccessStatusCode();
        var activities = (await app.FinishJobsAsync()).Where(a => a.Title.StartsWith("Remove the leftover")).ToList();
        Assert.AreEqual(4, activities.Count(a => a.Status == ActivityStatus.Succeeded), string.Join("\n", activities.Select(a => $"{a.Status} {a.Title}: {a.Summary}")));
        CollectionAssert.AreEquivalent(new[] { ".hidden.parts", "Seeding.r05.!qB", "Seeding.rar", "Subs/Deep/dutch.srt", "Subs/english.srt" }, Directory.EnumerateFiles(Place("Seeding"), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Select(path => Path.GetRelativePath(Place("Seeding"), path)).ToList());
        Assert.IsFalse((await InFoldersAsync()).Any(l => l.Path.StartsWith(Place("Seeding/"))));
    }

    [TestMethod]
    public async Task What_another_torrent_has_since_the_check_stays()
    {
        var torrent = new FakeTorrent("Seeding", "/downloads/movies", "radarr", "tracker.extras.example", 2 * Gigabyte, 1, "stalledUP", DateTime.UtcNow.AddDays(-30), 1) { Files = [new("Seeding/one.mkv", Gigabyte)] };
        var (app, client) = await StartAsync(fakes => fakes.Torrents.Add(torrent));
        await using var disposing = app;
        var path = $"{app.MediaDirectory}/torrents/movies/Seeding/two.mkv";
        await File.WriteAllTextAsync(path, "two");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-20));
        await app.SyncAsync();
        var two = (await FoundAsync(app)).Single(l => l.Name == "two.mkv");

        // Another torrent with the same folder came in, and it has that file.
        app.Fakes.Torrents.Add(torrent with { Hash = "00000000000000000000000000000000000000dd", Files = [new("Seeding/two.mkv", 3)] });
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(two) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover"));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "two.mkv is in use by the torrent Seeding in qbittorrent.");
        Assert.IsTrue(File.Exists(two.Path));
    }

    [TestMethod]
    public async Task What_the_library_points_to_is_not_left_behind()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var orphan = (await FoundAsync(app)).First(l => l.Reason == LeftoverReason.WithoutTorrent);
        File.CreateSymbolicLink($"{app.Fakes.ToLocal(app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true }).Folder)}/linked.mkv", orphan.Files[0].Path);
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(orphan) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover"));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "linked.mkv is a symbolic link to it");
        Assert.IsTrue(orphan.Files.All(f => File.Exists(f.Path)));
        await app.SyncAsync();
        Assert.IsFalse((await FoundAsync(app)).Any(l => l.Path == orphan.Path));
    }

    [TestMethod]
    public async Task Torrents_without_a_folder_of_their_own_are_not_confused_with_each_other()
    {
        FakeTorrent Loose(string name, double progress, params string[] files) => new(name, "/downloads/movies", "radarr", "tracker.loose.example", files.Length * Gigabyte, progress, progress < 1 ? "downloading" : "stalledUP", DateTime.UtcNow.AddDays(-30), 1) { Files = files.Select(f => new FakeTorrentFile(f, Gigabyte)).ToList() };
        await using var app = await TestApp.StartAsync(withFiles: false);
        app.Fakes.Torrents.AddRange([Loose("One", 1, "one.a.mkv", "one.b.mkv"), Loose("Two", 1, "two.a.mkv", "two.b.mkv"), Loose("Shares.With.Two", 1, "two.b.mkv", "two.c.mkv"), Loose("Three", 0.5, "three.mkv")]);
        app.Fakes.CreateFiles(app.MediaDirectory);
        var client = await app.LoginAsync();
        File.Move($"{app.MediaDirectory}/torrents/movies/three.mkv", $"{app.MediaDirectory}/torrents/movies/three.mkv.!qB");
        await app.AddServicesAsync("radarr", "sonarr", "qbittorrent");
        await app.SyncAsync();
        var found = await FoundAsync(app);
        Assert.IsTrue(found.Any(l => l.Name == "Velvet.Summit.1999.1080p"), "one torrent without a folder doesn't hide everything else: " + Describe(found));
        Assert.IsFalse(found.Any(l => l.Name.EndsWith(".mkv") || l.Name.EndsWith(".!qB")), Describe(found));

        // Each takes its own files, and not those of another one.
        async Task RemoveAsync(string name)
        {
            var torrent = await app.QueryAsync(db => db.Torrents.SingleAsync(t => t.Name == name));
            (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(torrent) })).EnsureSuccessStatusCode();
            await app.FinishJobsAsync();
        }

        bool[] There(params string[] files) => files.Select(f => File.Exists($"{app.MediaDirectory}/torrents/movies/{f}.mkv")).ToArray();
        await RemoveAsync("One");
        CollectionAssert.AreEqual(new[] { false, false, true, true, true }, There("one.a", "one.b", "two.a", "two.b", "two.c"));
        await RemoveAsync("Two");
        CollectionAssert.AreEqual(new[] { true, true, true }, There("two.a", "two.b", "two.c"), "another torrent has one of them, so all of them stay");
    }

    [TestMethod]
    public async Task Suddenly_far_more_than_normal_pauses_it()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var before = await FoundAsync(app);
        (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = true, mode = "Auto", confirmed = before.Where(l => l.CanGo).Select(LeftoverCheck.SeenOf) })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        for (var i = 0; i < 40; i++)
        {
            var download = new FakeUsenetDownload(5000 + i, $"Broken.Number.{i}.1080p.WEB", "movies", 5000, "FAILURE/UNPACK", DateTime.UtcNow.AddDays(-60)) { Files = [new($"Broken.Number.{i}.rar", 5000)] };
            app.Fakes.Usenet.Add(download);
            var path = app.Fakes.ToLocal($"/downloads/completed/movies/{download.Name}/{download.Files[0].Path}");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, new byte[5000]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-60));
            Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(path)!, DateTime.UtcNow.AddDays(-60));
        }

        var last = await app.LastActivityAsync();
        await client.PostAsync("/api/leftovers/check", null);
        var activity = (await app.FinishJobsAsync(last)).Single();
        Assert.IsTrue(activity.Steps.Any(s => s.Message.StartsWith("Paused the automatic removal of leftovers. 40 leftovers can be removed at once")), string.Join("\n", activity.Steps.Select(s => s.Message)));
        StringAssert.Contains(await app.QueryAsync(db => db.FeatureSettings.Where(f => f.Key == "leftovers").Select(f => f.Auto.PausedBecause).SingleAsync()), "Review the list before turning Auto back on.");
        var page = (await client.GetFromJsonAsync<LeftoverEndpoints.LeftoversDto>("/api/leftovers", TestApp.Json))!;
        Assert.AreEqual(40, page.Items.Count(l => l.CanGo && l.Client == "nzbget" && l.Explanation == "Download failed: unable to unpack the files."));
        Assert.IsTrue(page.HasMedia && page.Items.All(l => l.Files.All(f => File.Exists(f.Path))));
    }

    [TestMethod]
    [DataRow("FAILURE/HEALTH", "Download failed: too many articles are missing.")]
    [DataRow("DELETED/HEALTH", "Download failed: too many articles are missing.")]
    [DataRow("FAILURE/MOVE", "unable to move the files to the destination folder")]
    [DataRow("DELETED/BAD", "marked as bad")]
    [DataRow("DELETED/MANUAL", "Removed from the download client, but its files were not deleted.", Services.DownloadState.Removed)]
    [DataRow("FAILURE/SOMETHING", "Download failed (FAILURE/SOMETHING).")]
    [DataRow(null, "Download failed.")]
    public void What_went_wrong_is_said_in_words(string? detail, string expected, Services.DownloadState state = Services.DownloadState.Failed) =>
        StringAssert.Contains(LeftoverCheck.DescribeFailure(new Services.DownloadEntry("1", "Something", 1, state) { Detail = detail }), expected);

    [TestMethod]
    public async Task Automatic_only_removes_what_was_agreed_to()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var found = await FoundAsync(app);
        var ready = found.Where(l => l.CanGo).ToList();
        async Task<string> SaveAsync(HttpStatusCode expected, object body)
        {
            var answer = await client.PutAsJsonAsync("/api/features/leftovers", body);
            Assert.AreEqual(expected, answer.StatusCode);
            return await answer.Content.ReadAsStringAsync();
        }

        StringAssert.Contains(await SaveAsync(HttpStatusCode.BadRequest, new { enabled = true, mode = "Auto" }), "Review the list before you turn on Auto.");
        StringAssert.Contains(await SaveAsync(HttpStatusCode.BadRequest, new { enabled = true, mode = "Auto", confirmed = ready.Skip(1).Select(LeftoverCheck.SeenOf) }), "The list has changed: 1 item is new or different.");
        StringAssert.Contains(await SaveAsync(HttpStatusCode.BadRequest, new { enabled = true, mode = "Auto", confirmed = ready.Select(LeftoverCheck.SeenOf), options = new { minimumDays = 2, reasons = new[] { "WithoutTorrent" } } }), "Save the other settings and review the list before you turn on Auto.");
        await SaveAsync(HttpStatusCode.NoContent, new { enabled = true, mode = "Auto", confirmed = ready.Select(LeftoverCheck.SeenOf) });
        var removed = (await app.FinishJobsAsync()).Where(a => a.Title.StartsWith("Remove the leftover")).ToList();
        CollectionAssert.AreEquivalent(ready.Select(l => $"Remove the leftover {l.Name}").ToList(), removed.Select(a => a.Title).ToList());
        Assert.IsTrue(removed.All(a => a.Status == ActivityStatus.Succeeded), string.Join("\n", removed.Select(a => a.Summary)));
        await app.SyncAsync();
        await app.FinishJobsAsync();
        await app.ChangeAsync(db => db.FeatureSettings.Where(f => f.Key == "leftovers").ExecuteUpdateAsync(set => set.SetProperty(f => f.Auto.Confirmed, 100)));
        (await client.PostAsync("/api/leftovers/check", null)).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.AreEqual(0, await app.QueryAsync(db => db.FeatureSettings.Where(f => f.Key == "leftovers").Select(f => f.Auto.Confirmed).SingleAsync()), "what someone removed by hand doesn't make room for others");
        CollectionAssert.AreEqual(found.Where(l => !l.CanGo).Select(l => l.Path).ToList(), (await FoundAsync(app)).Select(l => l.Path).ToList());
        Assert.IsTrue(found.Where(l => !l.CanGo).SelectMany(l => l.Files).All(f => File.Exists(f.Path)));
    }

    [TestMethod]
    public async Task The_settings_decide_what_can_go()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = true, options = new { minimumDays = 20, reasons = new[] { "WithoutTorrent" } } })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsTrue((await FoundAsync(app)).All(l => l.CanGo == (l.Reason == LeftoverReason.WithoutTorrent)), Describe(await FoundAsync(app)));
        (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = true, options = new { minimumDays = 60, reasons = new[] { "WithoutTorrent" } } })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsTrue((await FoundAsync(app)).All(l => !l.CanGo), "the folders changed a month ago");
        foreach (var options in new object[] { new { minimumDays = 0 }, new { minimumDays = 5, reasons = new[] { "Busy" } }, new { minimumDays = 5, somethingElse = 1 } })
            Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = true, options })).StatusCode);
    }

    [TestMethod]
    [DataRow("qbittorrent", FakeFault.Empty)]
    [DataRow("qbittorrent", FakeFault.Down)]
    [DataRow("nzbget", FakeFault.Down)]
    [DataRow("nzbget", FakeFault.Odd)]
    [DataRow("radarr", FakeFault.Down)]
    [DataRow("sonarr", FakeFault.Dropped)]
    public async Task A_service_with_a_problem_leaves_the_list_as_it_was(string service, FakeFault fault)
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var before = await FoundAsync(app);
        app.Fakes.Faults[service] = fault;
        await app.SyncAsync();
        CollectionAssert.AreEqual(before.Select(l => (l.Path, l.Reason, l.CanGo)).ToList(), (await FoundAsync(app)).Select(l => (l.Path, l.Reason, l.CanGo)).ToList());
    }

    [TestMethod]
    public async Task An_empty_torrent_client_from_the_start_leaves_no_orphans()
    {
        await using var app = await TestApp.StartAsync(withFiles: true);
        await app.LoginAsync();
        app.Fakes.Faults["qbittorrent"] = FakeFault.Empty;
        await app.AddServicesAsync("radarr", "sonarr", "qbittorrent");
        await app.SyncAsync();
        Assert.AreEqual(0, (await FoundAsync(app)).Count, "every download would look as if its torrent is gone");
    }

    [TestMethod]
    public async Task Something_that_changed_since_the_check_stays()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var failed = (await FoundAsync(app)).First(l => l.Reason == LeftoverReason.Failed);
        await File.WriteAllTextAsync($"{failed.Path}/new.mkv", "it is being repaired");
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(failed) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the leftover"));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "Changed in the last few hours, so it may still be in use.");
        Assert.IsTrue(failed.Files.All(f => File.Exists(f.Path)));

        await app.SyncAsync();
        Assert.AreEqual((LeftoverReason.Busy, false), await app.QueryAsync(async db => (await db.Leftovers.Where(l => l.Path == failed.Path).Select(l => new { l.Reason, l.CanGo }).SingleAsync()) is { } now ? (now.Reason, now.CanGo) : default));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(failed) })).StatusCode);
    }

    [TestMethod]
    public async Task What_is_not_on_the_list_can_not_be_removed()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        foreach (var path in new[] { "/etc", $"{app.MediaDirectory}/library", $"{app.MediaDirectory}/library/../usenet" })
            Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { new { path, seen = "" } })).StatusCode);
    }
}
