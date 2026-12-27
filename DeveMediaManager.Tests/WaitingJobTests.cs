using System.Net.Http.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Duplicates;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DeveMediaManager.Tests;

/// <summary>Something can wait for hours before its turn comes. By then it may be gone, or nobody may want it anymore.</summary>
[TestClass]
public class WaitingJobTests
{
    private static async Task<(TestApp App, HttpClient Client)> StartAsync()
    {
        var app = await TestApp.StartAsync(withFiles: true);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "tautulli", "seerr", "qbittorrent", "nzbget");
        await app.SyncAsync();
        return (app, client);
    }

    private static async Task<Activity> RunAsync(TestApp app, JobKind kind, object payload)
    {
        var last = await app.LastActivityAsync();
        await app.Services.GetRequiredService<JobQueue>().AddAsync([JobQueue.Create(kind, payload, "Do it", "Test", "test", "test")], CancellationToken.None);
        return (await app.FinishJobsAsync(last)).Single(a => a.Title == "Do it");
    }

    [TestMethod]
    public async Task What_is_gone_by_now_is_no_problem()
    {
        await using var app = await TestApp.StartAsync();
        foreach (var (kind, payload) in new (JobKind, object)[]
        {
            (JobKind.RemoveTitle, new TitleRemover.Payload(9999, "Movie:tmdb:1", MediaKind.Movie, "Something", null, null)), (JobKind.RemoveTorrent, new TorrentRemover.Payload(9999, "abc", "Something", null, "")),
            (JobKind.RemoveLeftover, new LeftoverRemover.Payload("/media/something", false, "")), (JobKind.LinkDuplicates, new DuplicateLinker.Payload(9999, false))
        })
        {
            var activity = await RunAsync(app, kind, payload);
            Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, activity.Summary);
            StringAssert.Contains(activity.Summary, kind == JobKind.LinkDuplicates ? "Nothing to link: these files were already hardlinked or have changed." : "Nothing to remove: it no longer exists.");
        }
    }

    [TestMethod]
    public async Task What_is_no_longer_automatic_stays()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var torrent = await app.QueryAsync(db => db.Torrents.AsNoTracking().FirstAsync(t => t.Use == TorrentUse.NoLongerNeeded));
        var leftover = await app.QueryAsync(db => db.Leftovers.AsNoTracking().FirstAsync(l => l.CanGo));
        var set = new DuplicateSet { State = DuplicateState.Found, Explanation = "Test", Files = [] };
        await app.ChangeAsync(db => Task.FromResult(db.DuplicateSets.Add(set)));
        StringAssert.Contains((await RunAsync(app, JobKind.RemoveTorrent, new TorrentRemover.Payload(torrent.ServiceConnectionId, torrent.Hash, torrent.Name, torrent.Tracker, TorrentJudge.SeenOf(torrent)))).Summary, "it no longer matches the rule for its tracker.");
        StringAssert.Contains((await RunAsync(app, JobKind.RemoveLeftover, new LeftoverRemover.Payload(leftover.Path, true, LeftoverCheck.SeenOf(leftover)))).Summary, "Auto is turned off or paused for leftovers.");
        StringAssert.Contains((await RunAsync(app, JobKind.LinkDuplicates, new DuplicateLinker.Payload(set.Id, true))).Summary, "Auto has been turned off for duplicates.");
        Assert.AreEqual(0, app.Fakes.Changes.Count, string.Join(", ", app.Fakes.Changes));
        Assert.IsTrue(torrent.Files.Concat(leftover.Files).All(f => File.Exists(f.Path)));
    }

    [TestMethod]
    public async Task What_a_service_does_not_have_anymore_goes_off_the_list()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var movie = app.Fakes.Titles.First(t => t.IsMovie && t.SizeBytes > 0 && t.IsManaged);
        var series = app.Fakes.Titles.First(t => !t.IsMovie && t.IsManaged && t.Seasons.Count(s => s.OnDisk.Count > 0) > 1);
        var season = series.Seasons.First(s => s.OnDisk.Count > 0).Number;
        var torrent = app.Fakes.Torrents[0];
        app.Fakes.Titles = app.Fakes.Titles.Where(t => t != movie).Select(t => t == series ? t with { Seasons = t.Seasons.Select(s => s.Number == season ? s with { OnDisk = [], SizeBytes = 0 } : s).ToList() } : t).ToList();
        app.Fakes.RemoveTorrent(torrent, withFiles: false);

        async Task<Activity> RemoveAsync(MediaKind kind, FakeTitle title, int[]? seasons)
        {
            var id = await app.QueryAsync(db => db.MediaItems.Where(m => m.Kind == kind && m.Title == title.Title && m.ExternalId == title.Id).Select(m => m.Id).SingleAsync());
            var item = (await app.GetLibraryAsync(client, kind)).Items.Single(i => i.Id == id);
            var last = await app.LastActivityAsync();
            (await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item, seasons ?? []) } })).EnsureSuccessStatusCode();
            return (await app.FinishJobsAsync(last)).Single(a => a.Kind == ActivityKind.Titles);
        }

        Assert.AreEqual("Nothing to remove: it no longer exists in radarr.", (await RemoveAsync(MediaKind.Movie, movie, null)).Summary);
        Assert.IsFalse(await app.QueryAsync(db => db.MediaItems.AnyAsync(m => m.Kind == MediaKind.Movie && m.ExternalId == movie.Id && m.ServiceConnection!.Type == "radarr")));
        Assert.AreEqual("Nothing to remove: the files no longer exist.", (await RemoveAsync(MediaKind.Series, series, [season])).Summary);

        var client1 = await app.QueryAsync(db => db.Torrents.Where(t => t.Hash == torrent.Hash).Select(t => t.ServiceConnectionId).SingleAsync());
        Assert.AreEqual("Nothing to remove: it no longer exists in qbittorrent.", (await RunAsync(app, JobKind.RemoveTorrent, new TorrentRemover.Payload(client1, torrent.Hash, torrent.Name, null, ""))).Summary);
        Assert.IsFalse(await app.QueryAsync(db => db.Torrents.AnyAsync(t => t.Hash == torrent.Hash)));
        Assert.AreEqual(0, app.Fakes.Changes.Count, string.Join(", ", app.Fakes.Changes));
    }

    [TestMethod]
    public async Task By_hand_it_goes_on_without_Plex_and_says_what_is_not_known()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr" && i.SizeBytes > 0);
        app.Fakes.Faults["plex"] = FakeFault.Down;
        (await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item) } })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Warning, activity.Status, activity.Summary);
        Assert.IsTrue(activity.Steps.Any(s => s.Level == ActivityLevel.Warning && s.Message.EndsWith("Unable to check whether someone is watching it right now.")));
        Assert.IsTrue(activity.Steps.Any(s => s.Level == ActivityLevel.Warning && s.Message.EndsWith($"plex may keep showing {item.Title} until its next library scan.")));
        Assert.IsFalse(app.Fakes.Titles.Any(t => t.IsMovie && t.Title == item.Title && t.IsManaged));
    }

    /// <summary>A sync that read its lists before something was removed would put it back.</summary>
    [TestMethod]
    public async Task Nothing_is_removed_during_a_sync()
    {
        await using var app = await TestApp.StartAsync();
        var jobs = app.Services.GetRequiredService<JobQueue>();
        using (await app.Services.GetRequiredService<WorkLock>().TakeAsync(CancellationToken.None))
        {
            await jobs.AddAsync([JobQueue.Create(JobKind.RemoveLeftover, new LeftoverRemover.Payload("/media/something", false, ""), "Do it", "Test", "test", "test")], CancellationToken.None);
            await Task.Delay(500);
            Assert.IsTrue(await app.QueryAsync(db => db.Jobs.AllAsync(j => j.StartedAt == null)));
            Assert.IsFalse((await app.ActivityTitlesAsync()).Contains("Do it"));
        }

        await app.FinishJobsAsync();
        Assert.IsTrue((await app.ActivityTitlesAsync()).Contains("Do it"));
    }

    [TestMethod]
    public async Task What_still_waits_can_be_stopped()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await app.Services.GetServices<IHostedService>().OfType<JobWorker>().Single().StopAsync(CancellationToken.None);
        var items = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Take(3).ToList();
        (await client.PostAsJsonAsync("/api/library/remove", new { items = items.Select(i => TestApp.Chosen(i)) })).EnsureSuccessStatusCode();
        // The same thing twice is still only done once.
        (await client.PostAsJsonAsync("/api/library/remove", new { items = items.Select(i => TestApp.Chosen(i)) })).EnsureSuccessStatusCode();
        var waiting = (await client.GetFromJsonAsync<JobEndpoints.JobsDto>("/api/jobs", TestApp.Json))!.Jobs;
        CollectionAssert.AreEqual(items.Select(i => i.Id).ToList(), waiting.Select(j => j.Payload.GetProperty("itemId").GetInt32()).ToList());
        Assert.IsTrue(waiting.All(j => !j.IsRunning && j.Kind == JobKind.RemoveTitle));

        await client.DeleteAsync("/api/jobs");
        await client.DeleteAsync("/api/jobs");
        Assert.AreEqual(0, (await client.GetFromJsonAsync<JobEndpoints.JobsDto>("/api/jobs", TestApp.Json))!.Jobs.Count);
        var page = (await client.GetFromJsonAsync<ActivityEndpoints.ActivityPage>("/api/activity?kind=Settings", TestApp.Json))!;
        Assert.AreEqual("Cancelled 3 jobs before they started. Nothing was changed.", page.Items.Single(a => a.Title == "Cancel the queue").Summary);
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task The_history_comes_in_pages()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var runner = app.Services.GetRequiredService<IActivityRunner>();
        for (var i = 0; i < 120; i++) await runner.RecordAsync(new(i % 2 == 0 ? ActivityKind.Titles : ActivityKind.Torrents, $"Number {i}", "Test", "test"), "Done", i % 10 == 0 ? ActivityStatus.Warning : ActivityStatus.Succeeded);
        async Task<List<string>> ReadAllAsync(string filter)
        {
            var titles = new List<string>();
            for (long? before = null; ;)
            {
                var page = (await client.GetFromJsonAsync<ActivityEndpoints.ActivityPage>($"/api/activity?{filter}{(before is null ? "" : $"&before={before}")}", TestApp.Json))!;
                titles.AddRange(page.Items.Select(a => a.Title));
                if (!page.HasMore) return titles;
                before = page.Items[^1].Id;
            }
        }

        CollectionAssert.AreEqual(Enumerable.Range(0, 60).Select(i => $"Number {118 - (i * 2)}").ToList(), await ReadAllAsync("kind=Titles"));
        CollectionAssert.AreEqual(Enumerable.Range(0, 12).Select(i => $"Number {110 - (i * 10)}").ToList(), await ReadAllAsync("status=Warning"));
        Assert.AreEqual(await app.QueryAsync(db => db.Activities.CountAsync()), (await ReadAllAsync("")).Distinct().Count());
        var id = await runner.RunAsync(new(ActivityKind.Titles, "With steps", "Test", "test"), async log =>
        {
            await log.InfoAsync("First", "/media/one", 5);
            await log.WarnAsync("Second");
        });
        CollectionAssert.AreEqual(new[] { "First/media/one5", "Second" }, (await client.GetFromJsonAsync<List<ActivityEndpoints.StepDto>>($"/api/activity/{id}/steps", TestApp.Json))!.Select(s => $"{s.Message}{s.Path}{s.Bytes}").ToList());
    }
}
