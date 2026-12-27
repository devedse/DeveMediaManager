using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

[TestClass]
public class LibraryTests
{
    private static readonly string[] Sources = ["plex", "radarr", "sonarr", "tautulli", "seerr"];

    [TestMethod]
    public async Task Sync_brings_everything_together()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync(Sources);

        var activity = await app.SyncAsync();
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe(activity));

        foreach (var kind in Enum.GetValues<MediaKind>())
        {
            var library = await app.GetLibraryAsync(client, kind);
            var expected = app.Fakes.Titles.Where(t => t.IsMovie == (kind == MediaKind.Movie)).ToList();
            CollectionAssert.AreEquivalent(expected.Select(t => t.Title).ToList(), library.Items.Select(i => i.Title).ToList());

            foreach (var title in expected)
            {
                var item = library.Items.Single(i => i.Title == title.Title);
                Assert.AreEqual(title.IsManaged ? kind == MediaKind.Movie ? "radarr" : "sonarr" : "plex", item.Server, title.Title);
                Assert.AreEqual(title.Section.Title, item.Library);
                // Plex doesn't divide the size of a season exactly over its episodes.
                Assert.IsTrue(Math.Abs(title.SizeBytes - item.SizeBytes) < 200, $"{title.Title}: {title.SizeBytes} and {item.SizeBytes}");
                Assert.AreEqual((title.Is4K ? 2160 : 1080, title.Is4K ? "H.265" : "H.264", title.Rating, title.Minutes, title.Certification, title.Studio), (item.Resolution, item.VideoCodec, item.Rating, item.RuntimeMinutes, item.Certification, item.Studio));
                CollectionAssert.AreEquivalent(title.Genres.ToList(), item.Genres.ToList());
                Assert.IsNotNull(item.Poster);
                CollectionAssert.AreEqual(title.Seasons.Where(s => s.OnDisk.Count > 0).Select(s => (s.Number, s.OnDisk.Count)).ToList(), item.Seasons.Select(s => (s.Number, s.EpisodeFileCount)).ToList());

                CheckWatchers(app.Fakes, title, item);
                CollectionAssert.AreEqual(app.Fakes.Requests.Where(r => r.Title == title && !r.IsDeclined).OrderBy(r => r.CreatedAt).Select(r => $"{r.Person.Name} {string.Join(',', r.Seasons)}").ToList(),
                    item.Requests.Select(r => $"{r.User} {string.Join(',', r.Seasons)}").ToList(), $"requests of {title.Title}");
            }
        }

        // What was watched but is gone from the library still counts as watched.
        Assert.IsTrue(await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.MediaItemId == null)));

        var again = await app.SyncAsync();
        StringAssert.Contains(again.Summary, "0 added, 0 removed, 0 new plays");
        Assert.IsFalse(again.Steps.Any(s => s.Message.Contains("poster") || s.Message.Contains("changed")), Describe(again));
    }

    private static void CheckWatchers(FakeLibrary fakes, FakeTitle title, LibraryItemDto item)
    {
        // Plex only knows what was finished, and Tautulli only what happened since it was installed.
        var plays = fakes.Plays.Where(p => p.Title == title && (p.IsFinished || (p.Percent >= 10 && fakes.IsKnownToTautulli(p)))).ToList();
        var marks = fakes.Marked.Where(m => m.Title == title).ToList();
        Assert.AreEqual(plays.Count, item.PlayCount, $"plays of {title.Title}");
        CollectionAssert.AreEquivalent(plays.Concat(marks).Select(p => p.Person.Name).Distinct().ToList(), item.Watchers.Select(w => w.User).ToList(), $"watchers of {title.Title}");
        foreach (var watcher in item.Watchers)
        {
            var finished = plays.Concat(marks).Where(p => p.Person.Name == watcher.User && p.IsFinished).Select(p => (p.Season, p.Episode)).Distinct().ToList();
            var here = title.IsMovie ? finished.Count : finished.Count(e => title.Seasons.Single(s => s.Number == e.Season).OnDisk.Contains(e.Episode));
            Assert.AreEqual((here, finished.Count - here), (watcher.Completed, watcher.CompletedGone), $"{watcher.User} and {title.Title}");
            Assert.AreEqual(plays.All(p => p.Person.Name != watcher.User), watcher.OnlyMarked);
        }
    }

    [TestMethod]
    public async Task An_outage_keeps_what_is_known()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();
        var before = await CountAsync(app);

        foreach (var service in Sources) app.Fakes.Faults[service] = FakeFault.Down;
        var activity = await app.SyncAsync();

        Assert.AreEqual(ActivityStatus.Warning, activity.Status);
        Assert.AreEqual(before, await CountAsync(app));
        Assert.AreEqual(Sources.Length, await app.QueryAsync(db => db.ServiceConnections.CountAsync(c => c.SyncProblem != null)));
        StringAssert.Contains(activity.Summary, "Unable to sync plex, radarr, sonarr, tautulli and seerr.");
    }

    [TestMethod]
    [DataRow("radarr", FakeFault.Empty)]
    [DataRow("radarr", FakeFault.Odd)]
    [DataRow("sonarr", FakeFault.Empty)]
    [DataRow("sonarr", FakeFault.Odd)]
    [DataRow("plex", FakeFault.Empty)]
    [DataRow("plex", FakeFault.Incomplete)]
    [DataRow("tautulli", FakeFault.Empty)]
    [DataRow("tautulli", FakeFault.Odd)]
    [DataRow("tautulli", FakeFault.Incomplete)]
    [DataRow("seerr", FakeFault.Empty)]
    [DataRow("seerr", FakeFault.Incomplete)]
    public async Task An_answer_that_can_not_be_right_changes_nothing(string service, FakeFault fault)
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();
        var before = await CountAsync(app);

        app.Fakes.Faults[service] = fault;
        var activity = await app.SyncAsync();

        Assert.AreEqual(ActivityStatus.Warning, activity.Status, Describe(activity));
        Assert.AreEqual(before, await CountAsync(app), Describe(activity));
        Assert.AreEqual(service, await app.QueryAsync(db => db.ServiceConnections.Where(c => c.SyncProblem != null).Select(c => c.Name).SingleAsync()));

        app.Fakes.Faults.Clear();
        Assert.AreEqual(ActivityStatus.Succeeded, (await app.SyncAsync()).Status);
        Assert.IsFalse(await app.QueryAsync(db => db.ServiceConnections.AnyAsync(c => c.SyncProblem != null)));
    }

    [TestMethod]
    public async Task Every_change_is_logged()
    {
        await using var app = await TestApp.StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 150, series: 5));
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();

        var gone = app.Fakes.Titles.Where(t => t is { IsMovie: true, IsManaged: true }).Take(70).ToList();
        app.Fakes.Titles.RemoveAll(gone.Contains);
        var fresh = gone[0] with { Id = 5000, Title = "Brand New", DatabaseId = 5000 };
        app.Fakes.Titles.Add(fresh);
        var activity = await app.SyncAsync();

        StringAssert.Contains(activity.Summary, "1 added, 70 removed");
        foreach (var title in gone) Assert.IsTrue(activity.Steps.Any(s => s.Message == $"No longer in radarr: {title.Title}" && s.Bytes == title.SizeBytes && s.Path == title.Folder), title.Title);
        Assert.IsTrue(activity.Steps.Any(s => s.Message == "New: Brand New"));
        var watched = gone.First(g => app.Fakes.Plays.Any(play => play.Title == g)).Title;
        Assert.IsTrue(await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.MediaItemId == null && p.Title == watched)), "the plays stay, also when the title is gone");
    }

    [TestMethod]
    public async Task Plays_that_are_corrected_or_removed_elsewhere_follow()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("tautulli");
        await app.SyncAsync();
        var known = app.Fakes.Plays.Where(app.Fakes.IsKnownToTautulli).ToList();
        Assert.AreEqual(known.Count, await app.QueryAsync(db => db.MediaPlays.CountAsync()));

        app.Fakes.Plays.Remove(known[0]);
        app.Fakes.Plays[app.Fakes.Plays.IndexOf(known[1])] = known[1] with { Percent = 33 };
        // Someone imports an old history: these plays are older than everything that is known.
        app.Fakes.Plays.Add(new FakePlay(90_000, known[2].Title, known[2].Person, app.Fakes.TautulliSince.AddMinutes(1), 60, 100, known[2].Season, known[2].Episode));
        await app.SyncAsync();

        var stored = await app.QueryAsync(db => db.MediaPlays.ToDictionaryAsync(p => p.ExternalId));
        Assert.IsFalse(stored.ContainsKey(known[0].Id));
        Assert.AreEqual(33, stored[known[1].Id].PercentComplete);
        Assert.IsTrue(stored.ContainsKey(90_000));
    }

    [TestMethod]
    public async Task Losing_a_big_part_of_the_watch_history_is_seen_as_a_mistake()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("tautulli");
        await app.SyncAsync();
        var known = app.Fakes.Plays.Where(app.Fakes.IsKnownToTautulli).ToList();
        Assert.IsTrue(known.Count > 40);
        var few = known.Take(known.Count / 5).ToHashSet();
        app.Fakes.Plays.RemoveAll(few.Contains);
        Assert.AreEqual(ActivityStatus.Succeeded, (await app.SyncAsync()).Status);
        var left = known.Count - few.Count;
        Assert.AreEqual(left, await app.QueryAsync(db => db.MediaPlays.CountAsync()), "someone can clean up a part of it");

        var many = known.Skip(few.Count).Take(left / 3).ToHashSet();
        app.Fakes.Plays.RemoveAll(many.Contains);
        var activity = await app.SyncAsync();
        Assert.AreEqual(ActivityStatus.Warning, activity.Status);
        Assert.IsTrue(activity.Steps.Any(s => s.Message.Contains("are missing from tautulli")));
        Assert.AreEqual(left, await app.QueryAsync(db => db.MediaPlays.CountAsync()), "otherwise a movie would look as if nobody watched it");
    }

    [TestMethod]
    public async Task What_counts_as_watched_is_a_choice()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "tautulli");
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true } && app.Fakes.Plays.All(p => p.Title != t));
        app.Fakes.Plays.Add(new FakePlay(90_001, title, FakeLibrary.People[1], DateTime.UtcNow.AddDays(-1), 60, 4, 0, 0));
        await app.SyncAsync();

        Assert.IsEmpty(await WatchersAsync());
        var plays = await client.GetFromJsonAsync<List<PlayDto>>($"/api/library/items/{(await ItemAsync()).Id}/plays", TestApp.Json);
        Assert.IsFalse(plays!.Single().Counts, "it is still shown, but not counted");

        (await client.PutAsJsonAsync("/api/features/movies", new { enabled = true, minimumPercent = 0 })).EnsureSuccessStatusCode();
        Assert.HasCount(1, await WatchersAsync());
        CollectionAssert.Contains(await app.ActivityTitlesAsync(), "Change what counts as watched for Movies");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/features/movies", new { enabled = true, minimumPercent = 200 })).StatusCode);

        async Task<LibraryItemDto> ItemAsync() => (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.Title == title.Title);
        async Task<IReadOnlyList<WatcherDto>> WatchersAsync() => (await ItemAsync()).Watchers;
    }

    [TestMethod]
    public async Task A_page_that_is_off_is_not_synced()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync(Sources);
        (await client.PutAsJsonAsync("/api/features/series", new { enabled = false })).EnsureSuccessStatusCode();

        var activity = await app.SyncAsync();

        StringAssert.Contains(Describe(activity), "Syncing only movies");
        Assert.IsFalse(await app.QueryAsync(db => db.MediaItems.AnyAsync(m => m.Kind == MediaKind.Series)));
        Assert.IsFalse(await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.Kind == MediaKind.Series)));
        Assert.IsTrue(await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.Kind == MediaKind.Movie)));
        CollectionAssert.Contains(await app.ActivityTitlesAsync(), "Turn off Series");

        (await client.PutAsJsonAsync("/api/features/movies", new { enabled = false })).EnsureSuccessStatusCode();
        StringAssert.Contains((await app.SyncAsync()).Summary, "Skipped: the Movies and Series pages are both turned off.");
        Assert.IsTrue(await app.QueryAsync(db => db.MediaItems.AnyAsync()), "turning a page off doesn't throw anything away");
    }

    [TestMethod]
    public async Task Disconnecting_a_service_removes_what_came_from_it()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();
        Assert.IsTrue(await app.QueryAsync(db => db.MediaRequests.AnyAsync()));

        await RemoveAsync("seerr");
        Assert.IsFalse(await app.QueryAsync(db => db.MediaRequests.AnyAsync()));
        Assert.IsTrue(await app.QueryAsync(db => db.MediaPlays.AnyAsync()));

        await RemoveAsync("radarr");
        Assert.IsFalse(await app.QueryAsync(db => db.MediaItems.AnyAsync(m => m.ServiceConnection!.Type == "radarr")));
        Assert.IsTrue(await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.Kind == MediaKind.Movie)), "what was watched came from another service");
        // Without Radarr, Plex is the one that knows the movies.
        var managed = app.Fakes.Titles.First(t => t.IsMovie && t.IsManaged).Title;
        await TestApp.WaitUntilAsync(() => app.QueryAsync(db => db.MediaItems.AnyAsync(m => m.ServiceConnection!.Type == "plex" && m.Title == managed)), "a sync after disconnecting");

        async Task RemoveAsync(string type)
        {
            var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == type).Select(c => c.Id).SingleAsync());
            Assert.AreEqual(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/services/{id}")).StatusCode);
        }
    }

    [TestMethod]
    [DataRow("radarr")]
    [DataRow("plex")]
    [DataRow("tautulli")]
    [DataRow("seerr")]
    public async Task A_service_can_be_disconnected_during_a_sync(string type)
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "tautulli", "seerr");
        app.Fakes.Faults[type] = FakeFault.Slow;
        (await client.PostAsync("/api/library/sync", null)).EnsureSuccessStatusCode();
        await TestApp.WaitUntilAsync(() => Task.FromResult(app.Fakes.IsWaiting(type)), "the sync asks it something");

        var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == type).Select(c => c.Id).SingleAsync());
        Assert.AreEqual(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/services/{id}")).StatusCode);
        await TestApp.WaitUntilAsync(() => app.QueryAsync(db => db.Activities.AnyAsync(a => a.Kind == ActivityKind.Sync && a.Status == ActivityStatus.Succeeded && a.Reason == $"{type} was disconnected")), "the sync after that");
        var stopped = await app.QueryAsync(db => db.Activities.Where(a => a.Kind == ActivityKind.Sync).OrderBy(a => a.Id).FirstAsync());
        Assert.AreEqual("Cancelled, because a service was disconnected. A new sync starts right away.", stopped.Summary);
        Assert.IsTrue(await app.QueryAsync(db => db.MediaItems.AnyAsync()));
    }

    /// <summary>Radarr forgets its history together with a title, and later someone may connect a download client.</summary>
    [TestMethod]
    public async Task What_was_imported_is_remembered_without_a_download_client()
    {
        await using var app = await TestApp.StartAsync();
        await app.LoginAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        Assert.AreEqual(app.Fakes.Imports.Count(i => i.IsMovie), await app.QueryAsync(db => db.ImportRecords.CountAsync()));
    }

    [TestMethod]
    public async Task Posters_are_kept_here()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        app.Fakes.Faults["radarr"] = FakeFault.Down;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items[0];

        var poster = await client.GetAsync($"/api/library/items/{item.Id}/poster?v={item.Poster}");
        Assert.AreEqual("image/svg+xml", poster.Content.Headers.ContentType?.MediaType);
        StringAssert.Contains(string.Join(' ', poster.Headers.GetValues("Content-Security-Policy")), "default-src 'none'");
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/api/library/items/99999/poster")).StatusCode);
    }

    [TestMethod]
    public async Task The_last_year_shows_what_counts()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();

        foreach (var kind in Enum.GetValues<MediaKind>())
        {
            var plays = await client.GetFromJsonAsync<List<PlayDto>>($"/api/library/{kind}/last-year", TestApp.Json);
            var expected = app.Fakes.Plays.Where(p => p.Title.IsMovie == (kind == MediaKind.Movie) && p.StoppedAt >= DateTime.UtcNow.Date.AddDays(-371) && (p.Percent >= 10 || p.IsFinished)).ToList();
            Assert.IsNotEmpty(expected);
            Assert.AreEqual(expected.Count, plays!.Count(p => p.At >= DateTime.UtcNow.Date.AddDays(-371)));
            CollectionAssert.AreEquivalent(expected.Select(p => p.Person.Name).Distinct().ToList(), plays!.Select(p => p.User).Distinct().ToList());
            Assert.IsTrue(plays!.Any(p => p.ItemId is null), "also what is gone by now");
        }
    }

    [TestMethod]
    public void The_month_depends_on_where_you_are()
    {
        var item = new MediaItem { Id = 1, Title = "Quiet Harbor", SortTitle = "", Kind = MediaKind.Movie, ServiceConnection = new ServiceConnection { Type = "radarr", Name = "Radarr", Url = "" } };
        var lastHourOfJune = new DateTime(2026, 6, 30, 23, 0, 0, DateTimeKind.Utc);
        var play = new LibraryQuery.Play(1, 1, 1, "Alex", null, null, lastHourOfJune, 3600, 100, true, false);

        int[] Months(string zone, DateTime utcNow)
        {
            var info = TimeZoneInfo.FindSystemTimeZoneById(zone);
            return [.. LibraryQuery.ToDto(item, [play], TimeZoneInfo.ConvertTimeFromUtc(utcNow, info), info).MonthlyMinutes];
        }

        var middleOfJuly = new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.AreEqual(60, Months("Etc/UTC", middleOfJuly)[10], "June");
        Assert.AreEqual(60, Months("Europe/London", middleOfJuly)[11], "it was already July there");
        Assert.AreEqual(0, Months("Etc/UTC", middleOfJuly.AddYears(1)).Sum(), "more than 12 months ago");
    }

    [TestMethod]
    public async Task Activities_record_their_outcome()
    {
        await using var app = await TestApp.StartAsync();
        var runner = app.Services.GetRequiredService<IActivityRunner>();
        var start = new ActivityStart(ActivityKind.Settings, "Try", "Test", "test");

        await runner.RunAsync(start, log => log.InfoAsync("fine"));
        await runner.RunAsync(start, log => log.WarnAsync("hmm"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => runner.RunAsync(start, async log =>
        {
            await log.InfoAsync("so far so good");
            throw new InvalidOperationException("broken");
        }));

        var activities = await app.QueryAsync(db => db.Activities.Include(a => a.Steps).Where(a => a.Title == "Try").OrderBy(a => a.Id).ToListAsync());
        CollectionAssert.AreEqual(new[] { ActivityStatus.Succeeded, ActivityStatus.Warning, ActivityStatus.Failed }, activities.Select(a => a.Status).ToList());
        Assert.AreEqual("broken", activities[2].Summary);
        CollectionAssert.AreEqual(new[] { "so far so good", "broken" }, activities[2].Steps.Select(s => s.Message).ToList());
    }

    [TestMethod]
    public async Task Database_matches_the_model()
    {
        await using var app = await TestApp.StartAsync();
        Assert.IsFalse(await app.QueryAsync(db => Task.FromResult(db.Database.HasPendingModelChanges())), "Run: dotnet ef migrations add <Name> --project DeveMediaManager.Data");
    }

    private static string Describe(Activity activity) => $"{activity.Summary}\n{string.Join("\n", activity.Steps.Select(s => $"{s.Level}: {s.Message}"))}";

    private static Task<(int, int, int, int)> CountAsync(TestApp app) => app.QueryAsync(async db =>
        (await db.MediaItems.CountAsync(), await db.MediaPlays.CountAsync(), await db.MediaPlays.CountAsync(p => p.MediaItemId != null), await db.MediaRequests.CountAsync()));
}
