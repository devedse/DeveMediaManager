using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Features;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DeveMediaManager.Tests;

/// <summary>
/// Between looking and removing everything can change, even a moment before. Whatever is different by then stays, and the
/// history says why.
/// </summary>
[TestClass]
public class LookAgainTests
{
    private const long Gigabyte = 1L << 30;
    private const string Alpha = "tracker.alpha.example";
    private static readonly object Old = new { search = "", requester = "any", ranges = new { age = new int?[] { 30, null } }, choices = new { } };

    private static async Task<(TestApp App, HttpClient Client)> StartAsync(FakeLibrary? fakes, params string[] services)
    {
        var app = await TestApp.StartAsync(fakes, withFiles: true);
        var client = await app.LoginAsync();
        await app.AddServicesAsync(services);
        await app.SyncAsync();
        return (app, client);
    }

    private static JobWorker WorkerOf(TestApp app) => app.Services.GetServices<IHostedService>().OfType<JobWorker>().Single();

    /// <summary>Puts a job in the queue, changes something while it waits there, and then lets it run.</summary>
    private static async Task<Activity> ChangeWhileItWaitsAsync(TestApp app, Job job, Func<Task> change)
    {
        var last = await app.LastActivityAsync();
        await WorkerOf(app).StopAsync(CancellationToken.None);
        await app.ChangeAsync(db => Task.FromResult(db.Jobs.Add(job)));
        await change();
        await WorkerOf(app).StartAsync(CancellationToken.None);
        return (await app.FinishJobsAsync(last)).Single(a => a.Title == job.Title);
    }

    /// <summary>Everything in the media folder is somewhere else for a while, as if the disk isn't mounted.</summary>
    private sealed class Unmounted : IDisposable
    {
        private readonly string _elsewhere = Directory.CreateTempSubdirectory("DeveMediaManagerElsewhere").FullName;

        public Unmounted(string root, params string[] folders) => Add(root, folders);

        public void Add(string root, params string[] folders)
        {
            foreach (var folder in folders) Directory.Move($"{root}/{folder}", $"{_elsewhere}/{folder}");
        }

        public void Dispose() => Directory.Delete(_elsewhere, true);
    }

    private static void CreateVideo(string path, long size = 2 * Gigabyte)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        file.Write("another video"u8);
        file.SetLength(size);
    }

    // Torrents

    [TestMethod]
    [DataRow("a link in the library", "It stays: the rule of its tracker doesn't let it go anymore.")]
    [DataRow("another tracker", "It stays: the rule of its tracker doesn't let it go anymore.")]
    [DataRow("a paused rule", "It stays: the rule of its tracker doesn't let it go anymore.")]
    [DataRow("another folder", "changed since the last check, so it stays")]
    [DataRow("a disk that is gone", "The folder with your media isn't there right now")]
    [DataRow("a page that is off", "It stays: the Torrents page is turned off.")]
    [DataRow("half of its files", "It stays: the rule of its tracker doesn't let it go anymore.")]
    public async Task A_torrent_that_changed_while_it_waited_stays(string what, string because)
    {
        var (app, client) = await StartAsync(null, "radarr", "sonarr", "plex", "qbittorrent");
        await using var _ = app;
        await app.ChangeAsync(db => Task.FromResult(db.TrackerRules.Add(new TrackerRule { Tracker = Alpha, Mode = RemovalMode.Manual })));
        await app.SyncAsync();
        await app.ChangeAsync(db => db.TrackerRules.ExecuteUpdateAsync(set => set.SetProperty(r => r.Mode, RemovalMode.Auto)));
        var record = await app.QueryAsync(db => db.Torrents.AsNoTracking().FirstAsync(t => t.CanGo && t.Use == TorrentUse.NoLongerNeeded && !t.SharesFiles));
        var torrent = app.Fakes.Torrents.Single(t => t.Hash == record.Hash);
        var file = record.Files.MaxBy(f => f.SizeBytes)!.Path;
        void Replace(FakeTorrent other) => app.Fakes.Torrents[app.Fakes.Torrents.IndexOf(torrent)] = other;
        Job Create() => JobQueue.Create(JobKind.RemoveTorrent, new TorrentRemover.Payload(record.ServiceConnectionId, record.Hash, record.Name, Alpha, TorrentJudge.SeenOf(record)), "Remove it", "Test", "Schedule", TorrentCheck.GroupOf(Alpha));
        Unmounted? unmounted = null;
        var activity = await ChangeWhileItWaitsAsync(app, Create(), async () =>
        {
            switch (what)
            {
                case "a link in the library": File.CreateSymbolicLink($"{app.Fakes.ToLocal(app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true }).Folder)}/linked.mkv", file); break;
                case "another tracker": Replace(torrent with { Tracker = "tracker.private.example" }); break;
                case "a paused rule": await app.ChangeAsync(db => db.TrackerRules.ExecuteUpdateAsync(set => set.SetProperty(r => r.Auto.PausedBecause, "Something was odd."))); break;
                case "another folder":
                    Directory.CreateDirectory(app.Fakes.ToLocal("/downloads/kept"));
                    Directory.Move(app.Fakes.ToLocal(torrent.ContentPath), app.Fakes.ToLocal(torrent.ContentPath.Replace(torrent.Folder, "/downloads/kept")));
                    file = file.Replace(app.Fakes.ToLocal(torrent.Folder), app.Fakes.ToLocal("/downloads/kept"));
                    Replace(torrent with { Folder = "/downloads/kept" });
                    break;
                case "a disk that is gone": unmounted = new Unmounted(app.MediaDirectory, "library", "torrents", "usenet"); break;
                case "a page that is off":
                    (await client.PutAsJsonAsync("/api/features/torrents", new { enabled = false })).EnsureSuccessStatusCode();
                    Assert.IsFalse(await app.QueryAsync(db => db.Jobs.AnyAsync()), "what was waiting doesn't happen anymore");
                    await app.ChangeAsync(db => Task.FromResult(db.Jobs.Add(Create()))); // As if it had started just before.
                    break;
                case "half of its files": app.Fakes.Faults["qbittorrent"] = FakeFault.Incomplete; break;
            }
        });
        using (unmounted)
        {
            StringAssert.Contains(activity.Summary, because);
            Assert.IsFalse(app.Fakes.Changes.Any(change => change.EndsWith("/torrents/delete")), string.Join(", ", app.Fakes.Changes));
            if (unmounted is null) Assert.IsTrue(File.Exists(file));
        }
    }

    [TestMethod]
    public async Task Files_that_another_client_started_to_use_stay()
    {
        var other = FakeLibrary.Create(DateTime.UtcNow, movies: 0, series: 0);
        other.Torrents.Clear();
        var (app, client) = await StartAsync(null, "radarr", "sonarr", "plex", "qbittorrent");
        await using var _ = app;
        var record = await app.QueryAsync(db => db.Torrents.AsNoTracking().FirstAsync(t => t.Use == TorrentUse.NoLongerNeeded && !t.SharesFiles));
        other.Torrents.Add(app.Fakes.Torrents.Single(t => t.Hash == record.Hash) with { Hash = new string('c', 40), Tracker = "tracker.other.example" });
        await app.AddOtherAsync(other, "qbittorrent");
        await app.SyncAsync();
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(record) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the torrent"));
        Assert.AreEqual((ActivityStatus.Succeeded, 0L), (activity.Status, activity.BytesFreed), activity.Summary);
        Assert.IsTrue(record.Files.All(f => File.Exists(f.Path)), "the other client still needs them");
    }

    [TestMethod]
    public async Task An_import_only_counts_for_the_file_that_was_imported()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        // Two discs with files of the same name, of which Radarr only took one.
        var torrent = new FakeTorrent("Two.Discs", "/downloads/movies", "radarr", Alpha, 6 * Gigabyte, 1, "stalledUP", DateTime.UtcNow.AddDays(-90), 3) { Files = [new("Two.Discs/Disc 1/feature.mkv", 2 * Gigabyte), new("Two.Discs/Disc 2/feature.mkv", 4 * Gigabyte)] };
        fakes.Torrents.Add(torrent);
        fakes.Imports.Add(new FakeImport(9_001, true, 1, torrent.Hash.ToUpperInvariant(), torrent.Name, "/downloads/movies/Two.Discs/Disc 1/feature.mkv", DateTime.UtcNow.AddDays(-89)));
        var (app, _) = await StartAsync(fakes, "radarr", "sonarr", "plex", "qbittorrent");
        await using var disposing = app;
        await app.ChangeAsync(db => Task.FromResult(db.TrackerRules.Add(new TrackerRule { Tracker = Alpha })));
        await app.SyncAsync();
        Task<TorrentRecord> FindAsync() => app.QueryAsync(db => db.Torrents.AsNoTracking().SingleAsync(t => t.Hash == torrent.Hash));
        Assert.AreEqual((TorrentUse.NeverImported, false), ((await FindAsync()).Use, (await FindAsync()).CanGo), (await FindAsync()).Explanation);

        // The versions up to 1.0.9 only kept the name of the file. The place is read once more, for what was imported back then.
        await app.ChangeAsync(async db =>
        {
            await db.ImportRecords.ExecuteUpdateAsync(set => set.SetProperty(i => i.FilePath, (string?)null).SetProperty(i => i.ItemId, (int?)null));
            await db.Settings.Where(s => s.Key.StartsWith("ImportPaths:")).ExecuteDeleteAsync();
        });
        await app.SyncAsync();
        Assert.IsTrue(await app.QueryAsync(db => db.ImportRecords.AllAsync(i => i.FilePath != null && i.ItemId != null)));
        Assert.AreEqual((TorrentUse.NeverImported, false), ((await FindAsync()).Use, (await FindAsync()).CanGo), (await FindAsync()).Explanation);
    }

    [TestMethod]
    public async Task Half_a_list_of_files_is_never_taken_for_all_of_them()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        // The part that qBittorrent gives was imported, and what it leaves out never was.
        var torrent = new FakeTorrent("Double.Bill", "/downloads/movies", "radarr", Alpha, 6 * Gigabyte, 1, "stalledUP", DateTime.UtcNow.AddDays(-90), 3) { Files = [new("Double.Bill/first.mkv", 2 * Gigabyte), new("Double.Bill/second.mkv", 4 * Gigabyte)] };
        fakes.Torrents.Add(torrent);
        fakes.Imports.Add(new FakeImport(9_001, true, 1, torrent.Hash.ToUpperInvariant(), torrent.Name, "/downloads/movies/Double.Bill/first.mkv", DateTime.UtcNow.AddDays(-89)));
        fakes.Faults["qbittorrent"] = FakeFault.Incomplete;
        var (app, client) = await StartAsync(fakes, "radarr", "sonarr", "plex", "qbittorrent");
        await using var _ = app;
        await app.ChangeAsync(db => Task.FromResult(db.TrackerRules.Add(new TrackerRule { Tracker = Alpha })));
        await app.SyncAsync();
        var records = await app.QueryAsync(db => db.Torrents.AsNoTracking().ToListAsync());
        Assert.AreEqual((TorrentUse.Unknown, false), (records.Single(r => r.Hash == torrent.Hash).Use, records.Single(r => r.Hash == torrent.Hash).CanGo));

        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(records.Single(r => r.Hash == torrent.Hash)) })).EnsureSuccessStatusCode();
        StringAssert.Contains((await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the torrent")).Summary, "only gave a part of the files of Double.Bill");
        Assert.IsTrue(File.Exists(app.Fakes.ToLocal("/downloads/movies/Double.Bill/second.mkv")));

        // What was read before isn't kept either: with the whole list it knows better.
        fakes.Faults.Clear();
        await app.SyncAsync();
        Assert.AreEqual(2, (await app.QueryAsync(db => db.Torrents.AsNoTracking().SingleAsync(t => t.Hash == torrent.Hash))).Files.Count);
    }

    [TestMethod]
    public async Task Almost_the_ratio_that_a_tracker_asks_for_is_not_enough()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        foreach (var (name, ratio) in new[] { ("Not.Yet", 0.9996), ("Just.Enough", 1.0) })
        {
            var torrent = new FakeTorrent(name, "/downloads/movies", "radarr", "tracker.strict.example", Gigabyte, 1, "stalledUP", DateTime.UtcNow.AddDays(-9), ratio) { Files = [new($"{name}/{name}.mkv", Gigabyte)] };
            fakes.Torrents.Add(torrent);
            fakes.Imports.Add(new FakeImport(9_000 + fakes.Imports.Count, true, 1, torrent.Hash.ToUpperInvariant(), name, $"/downloads/movies/{name}/{name}.mkv", DateTime.UtcNow.AddDays(-8)));
        }

        var (app, _) = await StartAsync(fakes, "radarr", "sonarr", "plex", "qbittorrent");
        await using var disposing = app;
        await app.ChangeAsync(db => Task.FromResult(db.TrackerRules.Add(new TrackerRule { Tracker = "tracker.strict.example", MinimumDays = 5_000, MinimumRatio = 1 })));
        await app.SyncAsync();
        var records = await app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Tracker == "tracker.strict.example").ToListAsync());
        Assert.IsTrue(records.All(r => r.CanGo == (r.Name == "Just.Enough")), string.Join("\n", records.Select(r => r.Explanation)));
        StringAssert.Contains(records.Single(r => !r.CanGo).Explanation, "a ratio of 0.99");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_partly_used_torrent_stays_while_it_is_not_known_what_still_has_to_come_in(bool isKnown)
    {
        var (app, _) = await StartAsync(null, "radarr", "sonarr", "plex", "qbittorrent");
        await using var disposing = app;
        foreach (var tracker in app.Fakes.Torrents.Select(t => t.Tracker).Distinct()) await app.ChangeAsync(db => Task.FromResult(db.TrackerRules.Add(new TrackerRule { Tracker = tracker })));
        await app.ChangeAsync(db => db.Torrents.ExecuteDeleteAsync());
        // Only the question what was imported goes wrong, so everything else is known.
        app.Fakes.OnRequest = request => app.Fakes.Faults.Remove("sonarr", out var _);
        if (!isKnown) app.Fakes.OnRequest = request => { if (request.Contains("/sonarr/")) if (request.EndsWith("/queue")) app.Fakes.Faults["sonarr"] = FakeFault.Down; else app.Fakes.Faults.Remove("sonarr", out var _); };
        await app.SyncAsync();
        var partly = await app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Use == TorrentUse.PartlyInUse && !t.MayBeOnlyCopy).ToListAsync());
        if (isKnown) Assert.IsTrue(partly.Any(t => t.CanGo), "otherwise this says nothing");
        else Assert.IsFalse(partly.Any(t => t.CanGo), string.Join("\n", partly.Select(t => t.Explanation)));
    }

    // Movies and series

    [TestMethod]
    [DataRow("a video with the same name in a folder of its own", "There is a video in its folder that radarr doesn't know")]
    [DataRow("a video with other capitals", "There is a video in its folder that radarr doesn't know")]
    [DataRow("another folder", "radarr has it in another folder than at the last sync")]
    [DataRow("a better version", "radarr has other files of it than at the last sync")]
    [DataRow("someone who watches, but Plex doesn't say who", "plex")]
    [DataRow("a disk that is gone", "The folder with your media isn't there right now")]
    [DataRow("a disk that is gone, after a sync with only half of it", "The folder with your media isn't there right now")]
    [DataRow("an exclusion at the last moment", "demo excluded")]
    [DataRow("a better version at the last moment", "radarr is busy with it right now")]
    [DataRow("a rule that is made manual at the last moment", "It stays: the rule doesn't find it anymore.")]
    public async Task A_movie_that_changed_while_it_waited_stays(string what, string because)
    {
        var (app, client) = await StartAsync(null, "radarr", "sonarr", "plex", "tautulli");
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr" && i.AddedAt < DateTime.UtcNow.AddDays(-60) && i.SizeBytes > 0);
        var title = app.Fakes.Titles.Single(t => t.IsMovie && t.DatabaseId == item.TmdbId);
        var file = app.Fakes.ToLocal(title.MovieFile);
        await app.ChangeAsync(db => Task.FromResult(db.TitleRules.Add(new TitleRule { Id = 7, Kind = MediaKind.Movie, Name = "Old", FiltersJson = JsonSerializer.Serialize(Old), Mode = RemovalMode.Auto })));
        void Replace(FakeTitle other) => app.Fakes.Titles = app.Fakes.Titles.Select(t => t == title ? other : t).ToList();
        void AtTheLastMoment(int count, Action change) => app.Fakes.OnRequest = request => { if (request.EndsWith("/radarr/api/v3/moviefile") && --count == 0) change(); };
        void Change(Action<AppDbContext> change)
        {
            using var db = app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();
            change(db);
            db.SaveChanges();
        }

        Unmounted? unmounted = null;
        var job = TitleRules.CreateJob(MediaKind.Movie, item, null, 7, "Test", "Schedule", TitleRules.GroupOf(7));
        var activity = await ChangeWhileItWaitsAsync(app, job, async () =>
        {
            switch (what)
            {
                case "a video with the same name in a folder of its own": CreateVideo($"{Path.GetDirectoryName(file)}/Another cut/{Path.GetFileName(file)}"); break;
                case "a video with other capitals": CreateVideo($"{Path.GetDirectoryName(file)}/{Path.GetFileName(file).ToUpperInvariant()}"); break;
                case "another folder":
                    var moved = title with { FolderName = "Moved" };
                    Directory.Move(app.Fakes.ToLocal(title.Folder), app.Fakes.ToLocal(moved.Folder));
                    file = app.Fakes.ToLocal(moved.MovieFile);
                    Replace(moved);
                    break;
                case "a better version": Replace(title with { SizeBytes = title.SizeBytes + Gigabyte }); break;
                case "someone who watches, but Plex doesn't say who":
                    app.Fakes.Playing.Add((title, FakeLibrary.People[2]));
                    app.Fakes.Faults["plex"] = FakeFault.Incomplete;
                    break;
                case "a disk that is gone": unmounted = new Unmounted(app.MediaDirectory, "library", "torrents", "usenet"); break;
                case "a disk that is gone, after a sync with only half of it":
                    unmounted = new Unmounted(app.MediaDirectory, "library");
                    await app.SyncAsync();
                    await app.ChangeAsync(db => db.TitleRules.ExecuteUpdateAsync(set => set.SetProperty(r => r.Auto.PausedBecause, (string?)null))); // The sync ran the rule as well.
                    unmounted.Add(app.MediaDirectory, "torrents", "usenet");
                    break;
                case "an exclusion at the last moment": AtTheLastMoment(1, () => Change(db => db.KeptTitles.Add(ExcludedTitles.Create(db.MediaItems.Single(m => m.Id == item.Id), KeptTitle.EveryRule, "demo", DateTime.UtcNow)))); break;
                case "a better version at the last moment": AtTheLastMoment(2, () => Replace(title with { SizeBytes = title.SizeBytes + Gigabyte })); break;
                case "a rule that is made manual at the last moment": AtTheLastMoment(2, () => Change(db => db.TitleRules.ExecuteUpdate(set => set.SetProperty(r => r.Mode, RemovalMode.Manual)))); break;
            }
        });
        using (unmounted)
        {
            StringAssert.Contains(activity.Summary, because);
            Assert.IsFalse(app.Fakes.Changes.Any(change => change.StartsWith("DELETE")), $"{activity.Summary}\n{string.Join(", ", app.Fakes.Changes)}");
            if (unmounted is null) Assert.IsTrue(File.Exists(file));
        }
    }

    /// <summary>The proof that the test above says something: without a change it does go.</summary>
    [TestMethod]
    public async Task A_movie_that_did_not_change_goes()
    {
        var (app, client) = await StartAsync(null, "radarr", "sonarr", "plex", "tautulli");
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr" && i.AddedAt < DateTime.UtcNow.AddDays(-60) && i.SizeBytes > 0);
        await app.ChangeAsync(db => Task.FromResult(db.TitleRules.Add(new TitleRule { Id = 7, Kind = MediaKind.Movie, Name = "Old", FiltersJson = JsonSerializer.Serialize(Old), Mode = RemovalMode.Auto })));
        var job = TitleRules.CreateJob(MediaKind.Movie, item, null, 7, "Test", "Schedule", TitleRules.GroupOf(7));
        var activity = await ChangeWhileItWaitsAsync(app, job, () => Task.CompletedTask);
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, activity.Summary);
        Assert.IsTrue(app.Fakes.Changes.Any(change => change.StartsWith("DELETE /radarr")));
    }

    [TestMethod]
    public async Task An_episode_that_came_in_after_the_sync_keeps_the_series()
    {
        var (app, client) = await StartAsync(null, "sonarr", "plex", "tautulli");
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.First(i => i.Server == "sonarr" && i.NewestEpisodeAt < DateTime.UtcNow.AddDays(-60));
        var title = app.Fakes.Titles.Single(t => !t.IsMovie && t.DatabaseId == item.TvdbId);
        await app.ChangeAsync(db => Task.FromResult(db.TitleRules.Add(new TitleRule { Id = 7, Kind = MediaKind.Series, Name = "Old", FiltersJson = JsonSerializer.Serialize(Old), Mode = RemovalMode.Auto })));
        var job = TitleRules.CreateJob(MediaKind.Series, item, null, 7, "Test", "Schedule", TitleRules.GroupOf(7));
        var activity = await ChangeWhileItWaitsAsync(app, job, () =>
        {
            var season = title.Seasons[^1];
            var better = season with { AddedAt = DateTime.UtcNow, OnDisk = [.. season.OnDisk, 90], Episodes = 90, SizeBytes = season.FileBytes * (season.OnDisk.Count + 1) };
            app.Fakes.Titles = app.Fakes.Titles.Select(t => t == title ? t with { Seasons = [.. t.Seasons.SkipLast(1), better] } : t).ToList();
            return Task.CompletedTask;
        });
        StringAssert.Contains(activity.Summary, "sonarr has other files of it than at the last sync, so it stays. Sync first.");
        Assert.IsFalse(app.Fakes.Changes.Any(change => change.StartsWith("DELETE")));
    }

    [TestMethod]
    public async Task Two_folders_that_fit_equally_well_are_no_certainty()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 0);
        var title = fakes.Titles.First(t => t.IsManaged && t.AddedAt < DateTime.UtcNow.AddDays(-60));
        fakes.Titles = [title = title with { Root = "/media" }];
        fakes.Torrents.Clear();
        var app = await TestApp.StartAsync(fakes, withFiles: true);
        await using var _ = app;
        // With only one movie there is nothing else to compare with. The app would look in this one, while Radarr removes the other.
        Directory.CreateDirectory($"{app.MediaDirectory}/a/{Path.GetFileName(title.Folder)}");
        File.Copy(fakes.ToLocal(title.MovieFile), $"{app.MediaDirectory}/a/{Path.GetFileName(title.Folder)}/{Path.GetFileName(title.MovieFile)}");
        CreateVideo($"{fakes.ToLocal(title.Folder)}/Only here.mkv");
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.SizeBytes > 0);
        await app.ChangeAsync(db => Task.FromResult(db.TitleRules.Add(new TitleRule { Id = 7, Kind = MediaKind.Movie, Name = "Old", FiltersJson = JsonSerializer.Serialize(Old), Mode = RemovalMode.Auto })));
        var job = TitleRules.CreateJob(MediaKind.Movie, item, null, 7, "Test", "Schedule", TitleRules.GroupOf(7));
        var activity = await ChangeWhileItWaitsAsync(app, job, () => Task.CompletedTask);
        StringAssert.Contains(activity.Summary, "Its folder can't be found in the media folder with certainty");
        Assert.IsTrue(File.Exists($"{fakes.ToLocal(title.Folder)}/Only here.mkv"));
    }

    // Leftovers

    [TestMethod]
    [DataRow("a link in the library", "is a link to it, so it stays")]
    [DataRow("a folder of the library that can't be read", "stays.")]
    [DataRow("a movie that has it as its folder", "is a part of your library now, so it stays")]
    [DataRow("something else in its place", "changed since the last check, so it stays")]
    [DataRow("an import that is on its way", "It is waiting to be imported.")]
    [DataRow("a page that is off", "Leftovers page")]
    [DataRow("a longer wait", "It stays: the settings of the Leftovers page don't let it go anymore.")]
    public async Task A_leftover_that_changed_while_it_waited_stays(string what, string because)
    {
        if (what == "a folder of the library that can't be read" && (OperatingSystem.IsWindows() || Environment.UserName == "root")) return; // Nothing is closed for those.
        var (app, client) = await StartAsync(null, "radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        await using var _ = app;
        await app.ChangeAsync(async db =>
        {
            var setting = await db.FeatureSettings.SingleOrDefaultAsync(f => f.Key == "leftovers") ?? db.FeatureSettings.Add(new FeatureSetting { Key = "leftovers", Enabled = true }).Entity;
            setting.Mode = RemovalMode.Auto;
        });
        var leftover = await app.QueryAsync(db => db.Leftovers.AsNoTracking().FirstAsync(l => l.CanGo && l.Reason == LeftoverReason.Failed));
        var file = leftover.Files.MaxBy(f => f.SizeBytes)!;
        var movie = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true });
        var folder = app.Fakes.ToLocal(movie.Folder);
        var activity = await ChangeWhileItWaitsAsync(app, LeftoverCheck.CreateJob(leftover, true, "Schedule", LeftoverCheck.Group), async () =>
        {
            switch (what)
            {
                case "a link in the library": File.CreateSymbolicLink($"{folder}/linked.mkv", file.Path); break;
                case "a folder of the library that can't be read":
                    File.CreateSymbolicLink($"{folder}/linked.mkv", file.Path);
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.None);
                    break;
                case "a movie that has it as its folder":
                    var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "radarr").Select(c => c.Id).SingleAsync());
                    await app.ChangeAsync(db => db.MediaItems.Where(m => m.ServiceConnectionId == id && m.ExternalId == movie.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.Path, leftover.Path)));
                    break;
                case "something else in its place":
                    File.Delete(file.Path);
                    CreateVideo(file.Path, file.SizeBytes);
                    foreach (var place in new[] { file.Path, leftover.Path }) File.SetLastWriteTimeUtc(place, DateTime.UtcNow.AddDays(-12));
                    break;
                case "an import that is on its way": app.Fakes.Queue.Add(new FakeQueued(901, true, app.Fakes.Usenet.Single(d => d.Name == leftover.Name).DownloadId.ToUpperInvariant(), leftover.Name, "/somewhere/else", null)); break;
                case "a page that is off": (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = false })).EnsureSuccessStatusCode(); break;
                case "a longer wait": await app.ChangeAsync(db => db.FeatureSettings.Where(f => f.Key == "leftovers").ExecuteUpdateAsync(set => set.SetProperty(f => f.OptionsJson, """{"minimumDays":5000}"""))); break;
            }

            if (what == "a page that is off")
            {
                Assert.IsFalse(await app.QueryAsync(db => db.Jobs.AnyAsync()));
                await app.ChangeAsync(db => Task.FromResult(db.Jobs.Add(LeftoverCheck.CreateJob(leftover, true, "Schedule", LeftoverCheck.Group)))); // As if it had started just before.
            }
        });
        if (what == "a folder of the library that can't be read" && !OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        StringAssert.Contains(activity.Summary, because);
        Assert.IsTrue(File.Exists(file.Path), activity.Summary);
        Assert.AreEqual(0, activity.BytesFreed);
    }

    [TestMethod]
    public async Task A_new_download_with_the_name_of_an_old_one_is_something_else()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        // It came in a month ago, and something with the same name was imported last year.
        fakes.Orphans.Add(("/downloads/completed/movies/Twice.2020.1080p", [new("Twice.2020.1080p.mkv", 3 * Gigabyte)]));
        fakes.Imports.Add(new FakeImport(9_001, true, 1, "AB12", "Twice.2020.1080p", "/downloads/completed/movies/Twice.2020.1080p/Twice.2020.1080p.mkv", DateTime.UtcNow.AddYears(-1)));
        // This one has a number of its own, and a program in it. Radarr waits for another one with the same name.
        fakes.Usenet.Add(new FakeUsenetDownload(7_001, "Same.Name.2021.1080p", "movies", Gigabyte, "SUCCESS/ALL", DateTime.UtcNow.AddDays(-40)) { Files = [new("Same.Name.2021.1080p.exe", Gigabyte)] });
        fakes.Queue.Add(new FakeQueued(902, true, "FFFF0002", "Same.Name.2021.1080p", "/elsewhere/Same.Name.2021.1080p", "Not enough space"));
        var (app, client) = await StartAsync(fakes, "radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        await using var _ = app;
        var found = await app.QueryAsync(db => db.Leftovers.AsNoTracking().ToListAsync());
        var twice = found.Single(l => l.Name == "Twice.2020.1080p");
        Assert.AreEqual((LeftoverReason.Unknown, false), (twice.Reason, twice.CanGo), twice.Explanation);
        var same = found.Single(l => l.Name == "Same.Name.2021.1080p");
        Assert.AreEqual((LeftoverReason.Suspicious, null), (same.Reason, same.QueueId), same.Explanation);
        (await client.PostAsJsonAsync("/api/leftovers/remove", new[] { TestApp.Chosen(same) })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsFalse(Directory.Exists(same.Path));
        Assert.AreEqual((0, true), (fakes.Blocked.Count, fakes.Queue.Any(q => q.Id == 902)), "Radarr still gets the other one");
    }

    [TestMethod]
    public async Task A_download_without_a_status_is_not_called_failed()
    {
        var (app, _) = await StartAsync(null, "radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        await using var disposing = app;
        var before = await app.QueryAsync(db => db.Leftovers.AsNoTracking().OrderBy(l => l.Path).ToListAsync());
        var index = app.Fakes.Usenet.FindIndex(d => d.Files.Count > 0 && d.Status == "SUCCESS/ALL");
        app.Fakes.Usenet[index] = app.Fakes.Usenet[index] with { Status = null! };
        var activity = await app.SyncAsync();
        Assert.AreEqual(ActivityStatus.Warning, activity.Status);
        Assert.IsTrue(activity.Steps.Any(s => s.Message.Contains("status of its downloads") && s.Message.EndsWith("What was left behind the last time stays on the list.")), string.Join("\n", activity.Steps.Select(s => s.Message)));
        CollectionAssert.AreEqual(before.Select(l => (l.Path, l.Reason)).ToList(), (await app.QueryAsync(db => db.Leftovers.AsNoTracking().OrderBy(l => l.Path).ToListAsync())).Select(l => (l.Path, l.Reason)).ToList());
    }

    // What waited since before an update

    [TestMethod]
    public async Task What_an_older_version_put_in_the_queue_stays()
    {
        var (app, _) = await StartAsync(null, "radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        await using var disposing = app;
        var torrent = await app.QueryAsync(db => db.Torrents.AsNoTracking().FirstAsync(t => t.Use == TorrentUse.NoLongerNeeded));
        var leftover = await app.QueryAsync(db => db.Leftovers.AsNoTracking().FirstAsync(l => l.CanGo));
        var item = await app.QueryAsync(db => db.MediaItems.AsNoTracking().FirstAsync(m => m.Kind == MediaKind.Movie && m.SizeBytes > 0 && m.ServiceConnection!.Type == "radarr"));
        // Without what someone saw when they chose it.
        foreach (var (kind, payload) in new (JobKind, object)[]
        {
            (JobKind.RemoveTorrent, new { connectionId = torrent.ServiceConnectionId, hash = torrent.Hash, name = torrent.Name, isAutomatic = false }), (JobKind.RemoveLeftover, new { path = leftover.Path, isAutomatic = false }),
            (JobKind.RemoveTitle, new { itemId = item.Id, key = TitleKey.For(item), kind = MediaKind.Movie, title = item.Title })
        })
        {
            var activity = await ChangeWhileItWaitsAsync(app, JobQueue.Create(kind, payload, "Do it", "Test", "demo", "by-hand"), () => Task.CompletedTask);
            Assert.AreEqual(ActivityStatus.Failed, activity.Status);
            StringAssert.Contains(activity.Summary, "changed since it was chosen, so it stays");
        }

        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }
}
