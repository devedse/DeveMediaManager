using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Tests;

/// <summary>
/// A media server often has more than movies and series, such as recordings of games. Someone can leave those libraries out.
/// What is in them stays in use, and a folder that can't be seen is only a problem when it is about the rest.
/// </summary>
[TestClass]
public class ServerLibraryTests
{
    private const long Gigabyte = 1L << 30;
    private const string Idle = """{"search":"","requester":"any","ranges":{"age":[30,null]},"choices":{}}""";

    /// <summary>A recording that only the media server knows.</summary>
    private static FakeTitle Recording(int number, string root, string? folder = null) =>
        new(5_000 + number, true, false, $"Recording {number}", 2020, 800_000 + number, Gigabyte + number, false, false, DateTime.UtcNow.AddDays(-300), [], [], [], "English", 0, 5, "", "") { Root = root, FolderName = folder };

    private static async Task<(TestApp App, HttpClient Client)> StartAsync(params FakeTitle[] recordings)
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        fakes.Titles.RemoveAll(t => !t.IsManaged && t.IsMovie);
        fakes.Titles.AddRange(recordings);
        var app = await TestApp.StartAsync(fakes, withFiles: true);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        return (app, client);
    }

    /// <summary>In folders in folders, the way people sort those.</summary>
    private static FakeTitle[] Recordings() => [.. Enumerable.Range(1, 12).Select(i => Recording(i, $"/media/recordings/{(i % 2 == 0 ? "Sorted" : "Not sorted")}", $"Game {i / 3}"))];

    private static Task<int> PlexAsync(TestApp app) => app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "plex").Select(c => c.Id).SingleAsync());
    private static async Task<List<ServerLibraries.LibraryDto>> LibrariesAsync(TestApp app, HttpClient client) => (await client.GetFromJsonAsync<List<ServerLibraries.LibraryDto>>($"/api/services/{await PlexAsync(app)}/libraries", TestApp.Json))!;

    private static async Task LeaveOutAsync(TestApp app, HttpClient client, params string[] names)
    {
        var ids = (await LibrariesAsync(app, client)).Where(library => names.Contains(library.Name)).Select(library => library.Id).ToList();
        Assert.HasCount(names.Length, ids);
        (await client.PutAsJsonAsync($"/api/services/{await PlexAsync(app)}/libraries", ids)).EnsureSuccessStatusCode();
    }

    private static async Task<LeftoverEndpoints.LeftoversDto> LeftoversAsync(HttpClient client) => (await client.GetFromJsonAsync<LeftoverEndpoints.LeftoversDto>("/api/leftovers", TestApp.Json))!;
    private static async Task<TorrentEndpoints.TorrentsDto> TorrentsAsync(HttpClient client) => (await client.GetFromJsonAsync<TorrentEndpoints.TorrentsDto>("/api/torrents", TestApp.Json))!;
    private static async Task<IReadOnlyList<HiddenFolder>> HiddenAsync(HttpClient client) => (await client.GetFromJsonAsync<FolderEndpoints.FoldersDto>("/api/folders", TestApp.Json))!.Hidden;

    [UnsupportedOSPlatform("windows")]
    private static void Close(string folder) => File.SetUnixFileMode(folder, UnixFileMode.None);

    [UnsupportedOSPlatform("windows")]
    private static void Open(string folder) => File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    [TestMethod]
    public async Task Recordings_that_can_not_be_seen_are_no_problem_once_their_library_is_left_out()
    {
        if (OperatingSystem.IsWindows()) return;
        // The first one is between the movies of Radarr, so it is known where the folders of Plex are.
        var (app, client) = await StartAsync([Recording(100, "/media/movies"), .. Recordings()]);
        await using var _ = app;
        var closed = $"{app.MediaDirectory}/library/recordings";
        Close(closed);
        try
        {
            var activity = await app.SyncAsync();
            var problem = $"No permission to read {closed}, but plex has 12 titles there. DeveMediaManager can't tell which downloads are still in use. Check Settings > Folders.";
            Assert.AreEqual(ActivityStatus.Warning, activity.Status);
            Assert.AreEqual(1, activity.Steps.Count(s => s.Message == $"{problem} Keeping the list from the last check."), string.Join("\n", activity.Steps.Select(s => s.Message)));
            var (leftovers, torrents) = (await LeftoversAsync(client), await TorrentsAsync(client));
            Assert.AreEqual((problem, 0, false), (leftovers.Problem, leftovers.Items.Count, leftovers.IsCurrent));
            Assert.AreEqual(problem, torrents.Problem);
            Assert.IsFalse(torrents.Torrents.Any(t => t.Use is TorrentUse.NoLongerNeeded or TorrentUse.NeverImported));
            var hidden = (await HiddenAsync(client)).Single();
            Assert.AreEqual((closed, HiddenBecause.NotAllowed, 12, "plex", "Home videos"), (hidden.Folder, hidden.Because, hidden.Titles, hidden.Services.Single(), hidden.Libraries.Single()));

            await LeaveOutAsync(app, client, "Home videos");
            await app.SyncAsync();
            (leftovers, torrents) = (await LeftoversAsync(client), await TorrentsAsync(client));
            Assert.AreEqual((null, true), (leftovers.Problem, leftovers.IsCurrent));
            Assert.IsNotEmpty(leftovers.Items.Where(l => l.CanGo));
            Assert.IsNull(torrents.Problem);
            Assert.IsTrue(torrents.Torrents.Any(t => t.Use == TorrentUse.NoLongerNeeded));
            Assert.IsEmpty(await HiddenAsync(client));
        }
        finally
        {
            Open(closed);
        }
    }

    [TestMethod]
    public async Task What_is_left_out_is_on_no_page_and_comes_back()
    {
        var (app, client) = await StartAsync(Recordings());
        await using var _ = app;
        app.Fakes.Plays.Add(new FakePlay(900_001, app.Fakes.Titles.Single(t => t.Title == "Recording 1"), FakeLibrary.People[0], DateTime.UtcNow.AddDays(-3), 300, 100, 0, 0));
        await app.SyncAsync();
        async Task<(int All, int Recordings, int Plays)> CountAsync()
        {
            var items = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items;
            return (items.Count, items.Count(item => item.Title.StartsWith("Recording ")), (await client.GetFromJsonAsync<List<PlayDto>>("/api/library/Movie/last-year", TestApp.Json))!.Count(play => play.Title == "Recording 1"));
        }

        var before = await CountAsync();
        Assert.AreEqual((12, 1), (before.Recordings, before.Plays));
        var libraries = await LibrariesAsync(app, client);
        CollectionAssert.AreEqual(new[] { "Movies Movie", "TV Shows Series", "Home videos Movie", "Kids Movie" }, libraries.Select(library => $"{library.Name} {library.Kind}").ToList(), "there is nothing to clean up in music");
        var recordings = libraries.Single(library => library.Name == "Home videos");
        Assert.AreEqual((12, 12 * Gigabyte + 78, false), (recordings.Titles, recordings.SizeBytes, recordings.IsLeftOut));

        await LeaveOutAsync(app, client, "Home videos");
        Assert.AreEqual((before.All - 12, 0, 0), await CountAsync(), "right away, and not only after the next sync");
        await app.SyncAsync();
        Assert.AreEqual((before.All - 12, 0, 0), await CountAsync());
        Assert.IsTrue((await LibrariesAsync(app, client)).Single(library => library.Name == "Home videos") is { IsLeftOut: true, Titles: 12 });
        var change = await app.QueryAsync(db => db.Activities.OrderBy(a => a.Id).FirstAsync(a => a.Title == "Change the libraries of plex"));
        Assert.AreEqual(("Excluded: Home videos.", "demo"), (change.Summary, change.TriggeredBy));

        await LeaveOutAsync(app, client);
        Assert.AreEqual(before, await CountAsync());
        Assert.AreEqual("Included again: Home videos.", await app.QueryAsync(db => db.Activities.Where(a => a.Title == "Change the libraries of plex").OrderByDescending(a => a.Id).Select(a => a.Summary).FirstAsync()));
    }

    [TestMethod]
    public async Task What_is_left_out_is_still_in_use()
    {
        // The media server shows these straight from the folders of the downloads. One of them has a torrent, and the other one hasn't.
        var (app, client) = await StartAsync(Recording(1, "/downloads/movies", "Loose.Recording"), Recording(2, "/downloads/movies", "Shared.Recording"), Recording(3, "/media/recordings"));
        await using var _ = app;
        var shared = app.Fakes.Titles.Single(t => t.Title == "Recording 2");
        app.Fakes.Torrents.Add(new FakeTorrent("Shared.Recording", "/downloads/movies", "radarr", "tracker.example", shared.SizeBytes, 1, "stalledUP", DateTime.UtcNow.AddDays(-300), 3) { Files = [new($"Shared.Recording/{Path.GetFileName(shared.MovieFile)}", shared.SizeBytes)] });
        await LeaveOutAsync(app, client, "Home videos");
        await app.SyncAsync();
        var leftovers = await LeftoversAsync(client);
        Assert.IsNull(leftovers.Problem);
        Assert.IsTrue(leftovers.Items.Any(l => l.Path.Contains("/torrents/movies/")), "otherwise this says nothing");
        Assert.IsFalse(leftovers.Items.Any(l => l.Name == "Loose.Recording"), "it is not left behind");
        Assert.AreEqual(TorrentUse.InUse, (await TorrentsAsync(client)).Torrents.Single(t => t.Name == "Shared.Recording").Use);

        // Without the media server nobody uses them.
        app.Fakes.Titles.RemoveAll(t => t.Title.StartsWith("Recording "));
        await app.SyncAsync();
        Assert.IsTrue((await LeftoversAsync(client)).Items.Any(l => l.Name == "Loose.Recording"));
        Assert.AreEqual(TorrentUse.NeverImported, (await TorrentsAsync(client)).Torrents.Single(t => t.Name == "Shared.Recording").Use);
    }

    [TestMethod]
    public async Task No_rule_removes_what_is_left_out()
    {
        var (app, client) = await StartAsync(Recordings());
        await using var _ = app;
        await app.SyncAsync();
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(item => item.Title == "Recording 1");
        await app.ChangeAsync(db => { db.TitleRules.Add(new TitleRule { Name = "Old", Kind = MediaKind.Movie, FiltersJson = Idle, Mode = RemovalMode.Auto, Auto = { Confirmed = 100 } }); return Task.CompletedTask; });
        async Task<List<int>> FoundAsync() => [.. (await (await client.PostAsJsonAsync("/api/title-rules/Movie/preview", new { filters = System.Text.Json.JsonSerializer.Deserialize<object>(Idle) })).Content.ReadFromJsonAsync<RemovalEndpoints.PreviewDto>(TestApp.Json))!.Ids];
        CollectionAssert.Contains(await FoundAsync(), item.Id);

        await LeaveOutAsync(app, client, "Home videos");
        CollectionAssert.DoesNotContain(await FoundAsync(), item.Id);
        StringAssert.StartsWith(await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.PausedBecause).SingleAsync()), "The included libraries of plex were changed");

        // As if it was chosen just before.
        await app.AddJobAsync(item.Id, null);
        app.Clock.Advance(TimeSpan.FromMinutes(2));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title == "Remove it");
        Assert.AreEqual((ActivityStatus.Failed, "Not removed: Recording 1 is in a Plex library that is no longer included on the Services page."), (activity.Status, activity.Summary));
        Assert.IsTrue(app.Fakes.Titles.Any(t => t.Title == "Recording 1"));
        // It can't be chosen anymore either.
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item) } })).StatusCode);
    }

    [TestMethod]
    public async Task A_title_is_only_left_out_when_every_library_that_has_it_is()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        await app.ChangeAsync(async db =>
        {
            (await db.ServiceConnections.SingleAsync(c => c.Type == "plex")).LeftOutLibraries = ["server:1", "server:2"];
            var radarr = await db.ServiceConnections.SingleAsync(c => c.Type == "radarr");
            foreach (var (libraries, i) in new List<string>[] { [], ["server:1"], ["server:1", "server:2"], ["server:1", "server:3"], ["another:1"] }.Select((libraries, i) => (libraries, i)))
                db.AllMediaItems.Add(new MediaItem { ServiceConnectionId = radarr.Id, ExternalId = i, Kind = MediaKind.Movie, Title = $"{i}", SortTitle = $"{i}", TmdbId = 7, LibraryIds = libraries, IsLeftOut = i == 0 });
        });
        await app.ChangeAsync(db => ServerLibraries.MarkAsync(db, CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "0", "3", "4" }, await app.QueryAsync(db => db.MediaItems.OrderBy(m => m.Title).Select(m => m.Title).ToListAsync()));

        // Which copy someone watched isn't known, so the ones that are left don't look unwatched.
        await app.ChangeAsync(async db =>
        {
            var copy = await db.AllMediaItems.SingleAsync(m => m.Title == "1");
            db.MediaPlays.Add(new MediaPlay { ServiceConnectionId = copy.ServiceConnectionId, ExternalId = 1, Kind = MediaKind.Movie, MediaItemId = copy.Id, Title = "1", UserName = "Someone", Person = "Someone", WatchedAt = DateTime.UtcNow.AddDays(-1), PercentComplete = 100, Completed = true });
        });
        var items = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items;
        Assert.HasCount(3, items);
        Assert.IsTrue(items.All(item => item.Watchers.Single().User == "Someone"));
        Assert.HasCount(1, (await client.GetFromJsonAsync<List<PlayDto>>($"/api/library/items/{items[0].Id}/plays", TestApp.Json))!);
    }

    [TestMethod]
    public async Task Only_a_media_server_that_answers_has_libraries()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var plex = await PlexAsync(app);
        var radarr = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "radarr").Select(c => c.Id).SingleAsync());
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync($"/api/services/{radarr}/libraries")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/services/{radarr}/libraries", Array.Empty<string>())).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/services/{plex}/libraries", new[] { "another:4" })).StatusCode);
        Assert.IsTrue((await LibrariesAsync(app, client)).All(library => library is { Titles: null, IsLeftOut: false }), "nothing was read yet");
        app.Fakes.Faults["plex"] = FakeFault.Down;
        Assert.AreEqual(HttpStatusCode.BadGateway, (await client.GetAsync($"/api/services/{plex}/libraries")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadGateway, (await client.PutAsJsonAsync($"/api/services/{plex}/libraries", Array.Empty<string>())).StatusCode);
        Assert.IsEmpty(await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "plex").Select(c => c.LeftOutLibraries).SingleAsync()));
    }

    // What can't be seen, and why

    [TestMethod]
    [DataRow("one title was deleted", null, null)]
    [DataRow("one recording was deleted, and its folder has others", null, null)]
    [DataRow("a folder that no service knows is closed", null, null)]
    [DataRow("a folder between the titles is closed", "library/movies/Unknown", "NotAllowed 0")]
    [DataRow("a folder in a title is closed", "library/movies/*/Extras", "NotAllowed 0")]
    [DataRow("the recordings are gone", "library/recordings", "NotThere 12")]
    [DataRow("the recordings are an empty folder", "library/recordings", "Empty 12")]
    [DataRow("the recordings are folders without a file", "library/recordings", "Empty 12")]
    [DataRow("a part of the recordings is gone", "library/recordings/Sorted", "NotThere 6")]
    [DataRow("the recordings are closed", "library/recordings", "NotAllowed 12")]
    public async Task What_can_not_be_seen_has_a_reason(string what, string? folder, string? expected)
    {
        if (OperatingSystem.IsWindows()) return;
        // The first one is between the movies of Radarr, so it is known where the folders of Plex are.
        var (app, client) = await StartAsync([Recording(100, "/media/movies"), Recording(101, "/media/movies"), .. Recordings()]);
        await using var _ = app;
        var library = $"{app.MediaDirectory}/library";
        var closed = what switch
        {
            "a folder that no service knows is closed" => $"{library}/photos",
            "a folder between the titles is closed" => $"{library}/movies/Unknown",
            "a folder in a title is closed" => $"{app.Fakes.ToLocal(app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true }).Folder)}/Extras",
            "the recordings are closed" => $"{library}/recordings",
            _ => null
        };
        switch (what)
        {
            case "one title was deleted": Directory.Delete(app.Fakes.ToLocal(app.Fakes.Titles.Single(t => t.Title == "Recording 101").Folder), true); break;
            case "one recording was deleted, and its folder has others": File.Delete(app.Fakes.ToLocal(app.Fakes.Titles.Single(t => t.Title == "Recording 4").MovieFile)); break;
            case "the recordings are gone": Directory.Delete($"{library}/recordings", true); break;
            case "the recordings are an empty folder": Directory.Delete($"{library}/recordings", true); Directory.CreateDirectory($"{library}/recordings"); break;
            case "the recordings are folders without a file": foreach (var file in Directory.EnumerateFiles($"{library}/recordings", "*", SearchOption.AllDirectories)) File.Delete(file); break;
            case "a part of the recordings is gone": Directory.Delete($"{library}/recordings/Sorted", true); break;
        }

        if (closed is not null)
        {
            Directory.CreateDirectory(closed);
            Close(closed);
        }

        try
        {
            await app.SyncAsync();
            var hidden = await HiddenAsync(client);
            var problem = (await LeftoversAsync(client)).Problem;
            if (folder is null)
            {
                Assert.IsEmpty(hidden, string.Join("\n", hidden));
                Assert.IsNull(problem);
                return;
            }

            var one = hidden.Single();
            StringAssert.Matches(one.Folder, new System.Text.RegularExpressions.Regex($"^{app.MediaDirectory}/{folder.Replace("*", "[^/]+")}$"));
            Assert.AreEqual(expected, $"{one.Because} {one.Titles}");
            StringAssert.Contains(problem, one.Folder);
            Assert.IsLessThan(300, problem!.Length, problem);
        }
        finally
        {
            if (closed is not null) Open(closed);
        }
    }

    /// <summary>
    /// What someone sees right after an update, or when they only press Check now: it isn't known yet which library of the
    /// server a title is in, only what that is called.
    /// </summary>
    [TestMethod]
    public async Task The_library_and_the_folders_of_everyone_are_known_whatever_is_wrong()
    {
        var (app, client) = await StartAsync([Recording(100, "/media/movies"), .. Recordings()]);
        await using var _ = app;
        await app.SyncAsync();
        var services = (await client.GetFromJsonAsync<FolderEndpoints.FoldersDto>("/api/folders", TestApp.Json))!.Services;
        Assert.IsTrue(services.All(service => service.WasLookedFor && service.Folders.Count > 0));
        var recordings = $"{app.MediaDirectory}/library/recordings";
        Directory.Delete(recordings, true);
        Directory.CreateDirectory(recordings);
        await app.ChangeAsync(async db =>
        {
            await db.AllMediaItems.ExecuteUpdateAsync(set => set.SetProperty(m => m.LibraryIds, new List<string>()));
            await db.Settings.Where(s => s.Key.StartsWith("FoundFolders:")).ExecuteDeleteAsync();
        });
        services = (await client.GetFromJsonAsync<FolderEndpoints.FoldersDto>("/api/folders", TestApp.Json))!.Services;
        Assert.IsTrue(services.All(service => !service.WasLookedFor && service.Folders.Count == 0));

        await client.PostAsync("/api/leftovers/check", null);
        await app.FinishJobsAsync();
        Assert.AreEqual($"{recordings} is empty inside the container, but plex has 12 titles there. DeveMediaManager can't tell which downloads are still in use. Check Settings > Folders.", (await LeftoversAsync(client)).Problem);
        Assert.AreEqual("Home videos", (await HiddenAsync(client)).Single().Libraries.Single());
        services = (await client.GetFromJsonAsync<FolderEndpoints.FoldersDto>("/api/folders", TestApp.Json))!.Services;
        Assert.AreEqual("", string.Join(", ", services.Where(service => service.Folders.Count == 0).Select(service => service.Name)), "what is wrong has nothing to do with these");
    }

    [TestMethod]
    [DataRow("/data/recordings", "/media/recordings", "NotAllowed", DisplayName = "the other services have the same names for it")]
    [DataRow("/media/recordings", "/media/recordings", "NotAllowed", DisplayName = "this app has the same name for it")]
    [DataRow("/elsewhere/recordings", null, "NotFound", DisplayName = "nobody knows that name")]
    public void The_folders_of_the_others_explain_what_is_wrong_when_nothing_of_a_service_is_found(string root, string? folder, string because)
    {
        if (OperatingSystem.IsWindows()) return;
        var scan = new DiskScan(DateTime.UtcNow, "/media", [], ["/media/movies", "/media/movies/One", "/media/movies/Two", "/media/recordings"], ["/media/recordings"]);
        var radarr = PathMap.Find(scan, [new("/data/movies/One"), new("/data/movies/Two")]);
        var plex = PathMap.Find(scan, [new($"{root}/a/1.mkv", 10), new($"{root}/b/2.mkv", 20)]);
        HiddenFolderFinder.Place Place(int id, int service, string path, PathMap map, string? here, bool isLeftOut = false) =>
            new(new(id, service, service == 1 ? "Radarr" : "Plex", service == 1 ? "radarr" : "plex", MediaKind.Movie, $"{id}", path, [], 10, null, isLeftOut), path, HiddenFolderFinder.FolderAbove(service == 1 ? path : HiddenFolderFinder.FolderAbove(path)), map, here);
        List<HiddenFolder> Find(bool isLeftOut) => new HiddenFolderFinder(scan, [Place(1, 1, "/data/movies/One", radarr, "/media/movies/One"), Place(2, 2, $"{root}/a/1.mkv", plex, null, isLeftOut), Place(3, 2, $"{root}/b/2.mkv", plex, null, isLeftOut)], [radarr, plex]).Find();
        var one = Find(false).Single();
        Assert.AreEqual((folder, because, 2, "Plex"), (one.Folder, one.Because.ToString(), one.Titles, one.Services.Single()));
        Assert.IsEmpty(Find(true));
    }

    [TestMethod]
    public async Task Many_folders_that_can_not_be_seen_still_make_a_short_message()
    {
        // Another container has more disks than this one, and nothing of that was found.
        var recordings = Enumerable.Range(1, 60).Select(i => Recording(i, $"/media/disk {i % 3}/recordings/{i}", $"Game {i}")).Append(Recording(100, "/media/movies")).ToArray();
        var (app, client) = await StartAsync(recordings);
        await using var _ = app;
        for (var i = 0; i < 3; i++) Directory.Delete($"{app.MediaDirectory}/library/disk {i}", true);
        await app.SyncAsync();
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 3).Select(i => $"{app.MediaDirectory}/library/disk {i}").ToList(), (await HiddenAsync(client)).Select(hidden => hidden.Folder).ToList());
        var problem = (await LeftoversAsync(client)).Problem!;
        StringAssert.StartsWith(problem, "3 folders of your library don't exist in the media folder, such as ");
        Assert.IsLessThan(400, problem.Length, problem);
    }
}
