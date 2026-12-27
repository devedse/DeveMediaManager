using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

/// <summary>What must happen when a title is removed, and above all when it must not.</summary>
[TestClass]
public class RemovalTests
{
    private static readonly string[] Sources = ["plex", "radarr", "sonarr", "tautulli", "seerr"];

    /// <summary>Not watched for half a year, and here for at least a month.</summary>
    private static readonly object Idle = new { search = "", requester = "any", ranges = new { idle = new int?[] { 183, null }, age = new int?[] { 30, null } }, choices = new { } };

    private static Task<(TestApp App, HttpClient Client)> StartAsync(bool withFiles = false, params string[] more) => StartAsync(null, withFiles, more);

    private static async Task<(TestApp App, HttpClient Client)> StartAsync(FakeLibrary? fakes, bool withFiles, params string[] more)
    {
        var app = await TestApp.StartAsync(fakes, withFiles);
        var client = await app.LoginAsync();
        await app.AddServicesAsync([.. Sources, .. more]);
        await app.SyncAsync();
        return (app, client);
    }

    private static async Task RemoveAsync(HttpClient client, params (int Id, int[]? Seasons)[] items)
    {
        var known = new List<LibraryItemDto>();
        foreach (var kind in new[] { MediaKind.Movie, MediaKind.Series }) known.AddRange((await client.GetFromJsonAsync<LibraryDto>($"/api/library/{kind}", TestApp.Json))!.Items);
        var answer = await client.PostAsJsonAsync("/api/library/remove", new { items = items.Select(i => TestApp.Chosen(known.Single(item => item.Id == i.Id), i.Seasons ?? [])) });
        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode, await answer.Content.ReadAsStringAsync());
    }

    private static string Describe(IEnumerable<Activity> activities) => string.Join("\n", activities.Select(a => $"{a.Status} {a.Title}: {a.Summary} [{a.Reason}]\n  " + string.Join("\n  ", a.Steps.Select(s => $"{s.Level} {s.Message} {s.Path}"))));

    [TestMethod]
    public async Task A_movie_is_removed_from_everything_that_knows_it()
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true } && app.Fakes.Requests.Any(r => r.Title == t && !r.IsDeclined) && app.Fakes.Torrents.All(torrent => torrent.Files.All(f => f.LibraryPath != t.MovieFile)));
        var file = app.Fakes.ToLocal(title.MovieFile);
        Assert.IsTrue(File.Exists(file));
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.Title == title.Title);
        var plays = await app.QueryAsync(db => db.MediaPlays.CountAsync());

        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);

        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe([activity]));
        Assert.AreEqual($"Remove {title.Title}", activity.Title);
        Assert.AreEqual("demo", activity.TriggeredBy);
        StringAssert.StartsWith(activity.Reason, "Selected manually: ");
        Assert.AreEqual(title.SizeBytes, activity.BytesFreed);
        Assert.IsTrue(activity.Steps.Any(s => s.Path == title.MovieFile && s.Bytes == title.SizeBytes), "it has to say which file is gone and how big it was");
        Assert.IsFalse(File.Exists(file));
        CollectionAssert.Contains(app.Fakes.Exclusions, title.DatabaseId, "an import list could add it again");
        Assert.IsFalse(app.Fakes.Requests.Any(r => r.Title == title), "people have to be able to ask for it again");
        Assert.AreEqual(0, app.Fakes.StillInPlex.Count, "Plex would still show it");
        Assert.IsFalse((await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Any(i => i.Id == item.Id));
        Assert.AreEqual(plays, await app.QueryAsync(db => db.MediaPlays.CountAsync()), "what people watched stays known");

        StringAssert.Contains((await app.SyncAsync()).Summary, "0 added, 0 removed", "the next sync has nothing to add to this");
    }

    [TestMethod]
    public async Task A_movie_that_a_torrent_still_uses_gives_no_space_back_yet()
    {
        var (app, client) = await StartAsync(withFiles: true, "qbittorrent");
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true } && app.Fakes.Torrents.Any(torrent => torrent.Files.Any(f => f.LibraryPath == t.MovieFile)));
        var id = await app.QueryAsync(db => db.MediaItems.Where(m => m.Title == title.Title && m.Kind == MediaKind.Movie).Select(m => m.Id).SingleAsync());
        await RemoveAsync(client, (id, null));

        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(0, activity.BytesFreed, Describe([activity]));
        StringAssert.Contains(activity.Summary, "is still in use by a download, see the Torrents page.");
        Assert.IsFalse(File.Exists(app.Fakes.ToLocal(title.MovieFile)));

        // Its torrent was in use, and now it is what is left over from the movie.
        await app.SyncAsync();
        var torrent = app.Fakes.Torrents.First(t => t.Files.Any(f => f.LibraryPath == title.MovieFile));
        var record = await app.QueryAsync(db => db.Torrents.SingleAsync(t => t.Hash == torrent.Hash));
        Assert.AreEqual(TorrentUse.NoLongerNeeded, record.Use, "Radarr forgot that it imported it, but this app may not");
        Assert.IsFalse(record.CanGo, "its tracker has no rule");
        StringAssert.Contains(record.Explanation, "There is no rule for tracker.");
    }

    [TestMethod]
    public async Task One_season_goes_and_the_others_stay()
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: false, IsManaged: true } && t.Seasons.Count(s => s.OnDisk.Count > 0) >= 3 && app.Fakes.Requests.Any(r => r.Title == t && !r.IsDeclined) && app.Fakes.Torrents.All(torrent => !torrent.Name.StartsWith(t.Title.Replace(' ', '.'))));
        var season = title.Seasons.First(s => s.OnDisk.Count > 0);
        var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.Title == title.Title);

        await RemoveAsync(client, (item.Id, [season.Number]));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);

        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe([activity]));
        Assert.AreEqual($"Remove season {season.Number} of {title.Title}", activity.Title);
        Assert.IsTrue(Math.Abs(activity.BytesFreed - season.SizeBytes) < 100, Describe([activity]));
        CollectionAssert.Contains(app.Fakes.Unmonitored.ToList(), (title.Id, season.Number), "Sonarr would download it again");
        var changes = app.Fakes.Changes.ToList();
        Assert.IsTrue(changes.IndexOf($"PUT /sonarr/api/v3/series/{title.Id}") < changes.IndexOf("DELETE /sonarr/api/v3/episodefile/bulk"), "first it has to stop looking for them");
        Assert.AreEqual(1, app.Fakes.AvailabilityChecks);
        Assert.IsTrue(app.Fakes.Requests.Any(r => r.Title.Title == title.Title), "the requests for the other seasons stay");
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(app.Fakes.ToLocal(title.EpisodeFile(season.Number, season.OnDisk[0])))));

        var after = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.Id == item.Id);
        CollectionAssert.AreEqual(item.Seasons.Where(s => s.Number != season.Number).Select(s => (s.Number, s.EpisodeFileCount, s.SizeBytes)).ToList(), after.Seasons.Select(s => (s.Number, s.EpisodeFileCount, s.SizeBytes)).ToList());
        StringAssert.Contains((await app.SyncAsync()).Summary, "0 added, 0 removed");
        Assert.AreEqual(after.SizeBytes / 1000, (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.Id == item.Id).SizeBytes / 1000);
    }

    [TestMethod]
    public async Task A_download_that_still_waits_does_not_bring_a_season_back()
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: false, IsManaged: true } && t.Seasons.Count(s => s.OnDisk.Count > 0) >= 3);
        var numbers = title.Seasons.Where(s => s.OnDisk.Count > 0).Select(s => s.Number).ToList();
        var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.Title == title.Title);
        // One row per episode, as Sonarr has it. The last download has two seasons in it.
        app.Fakes.Queue.AddRange([
            new(601, false, "AAAA", "Whole.Season", "/downloads/tv/Whole.Season", "No files found", title.Id, numbers[0]), new(602, false, "AAAA", "Whole.Season", "/downloads/tv/Whole.Season", "No files found", title.Id, numbers[0]),
            new(603, false, "BBBB", "Of.Another.Series", "/downloads/tv/Of.Another.Series", null, title.Id + 1, numbers[0]),
            new(604, false, "CCCC", "Two.Seasons", "/downloads/tv/Two.Seasons", null, title.Id, numbers[1]), new(605, false, "CCCC", "Two.Seasons", "/downloads/tv/Two.Seasons", null, title.Id, numbers[2])]);

        await RemoveAsync(client, (item.Id, [numbers[0]]));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe([activity]));
        Assert.IsTrue(activity.Steps.Any(s => s.Message.Contains("Removed \"Whole.Season\" from the queue of sonarr")), Describe([activity]));
        Assert.AreEqual(0, app.Fakes.Titles.Single(t => t.Id == title.Id && !t.IsMovie).Seasons.Single(s => s.Number == numbers[0]).OnDisk.Count, "it came back");
        CollectionAssert.AreEqual(new[] { "Whole.Season" }, app.Fakes.Ignored, "the download client keeps it");
        CollectionAssert.IsSubsetOf(new[] { "BBBB", "CCCC" }, app.Fakes.Queue.Select(q => q.DownloadId).ToList());

        // Of the one with two seasons in it, the other season still has to come in.
        app.Fakes.Changes.Clear();
        await RemoveAsync(client, (item.Id, [numbers[1]]));
        activity = (await app.FinishJobsAsync(activity.Id)).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Failed, activity.Status, Describe([activity]));
        StringAssert.Contains(activity.Summary, "Two.Seasons");
        Assert.AreEqual(0, app.Fakes.Changes.Count(change => change.Contains("sonarr")), "nothing may change when it doesn't go through");

        await RemoveAsync(client, (item.Id, [numbers[1], numbers[2]]));
        activity = (await app.FinishJobsAsync(activity.Id)).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe([activity]));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Nothing_goes_while_the_disk_of_a_service_is_not_there(bool isMovie)
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        var service = isMovie ? "radarr" : "sonarr";
        var items = (await app.GetLibraryAsync(client, isMovie ? MediaKind.Movie : MediaKind.Series)).Items.Where(i => i.Server == service && (isMovie || i.Seasons.Count > 1)).Take(2).ToList();
        app.Fakes.Faults[service] = FakeFault.NoDisk;
        app.Fakes.Changes.Clear();

        await RemoveAsync(client, (items[0].Id, null), (items[1].Id, isMovie ? null : [items[1].Seasons[0].Number]));
        var activities = await app.FinishJobsAsync();
        var first = activities.First(a => a.Status == ActivityStatus.Failed);
        StringAssert.Contains(first.Summary, "is missing. Check that the disk is mounted.");
        Assert.IsTrue(activities.Any(a => a.Title == "Cancel 1 other job"), Describe(activities));
        Assert.AreEqual(0, app.Fakes.Changes.Count(change => change.Contains(service)), "it would forget the title and leave the files");

        if (isMovie) return;
        await RemoveAsync(client, (items[1].Id, [items[1].Seasons[0].Number]));
        Assert.AreEqual(ActivityStatus.Failed, (await app.FinishJobsAsync(activities.Max(a => a.Id))).Single(a => a.Kind == ActivityKind.Titles).Status);
        Assert.AreEqual(0, app.Fakes.Changes.Count(change => change.Contains(service)));
    }

    [TestMethod]
    [DataRow(7, "will be freed when it is emptied, which happens after 7 days.")]
    [DataRow(0, "will be freed when it is emptied, which doesn't happen automatically.")]
    public async Task What_goes_to_a_recycle_bin_gives_no_space_back_yet(int days, string expected)
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        app.Fakes.RecycleBinDays = days;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr");
        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe([activity]));
        Assert.AreEqual(0, activity.BytesFreed);
        StringAssert.Contains(activity.Summary, "Moved to the recycling bin of radarr (/media/.bin).");
        StringAssert.Contains(activity.Summary, expected);
    }

    [TestMethod]
    public async Task All_seasons_together_are_still_not_the_whole_series()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.First(i => i.Server == "sonarr" && i.Seasons.Count > 1);
        await RemoveAsync(client, (item.Id, item.Seasons.Select(s => s.Number).ToArray()));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual($"Remove seasons {string.Join(", ", item.Seasons.SkipLast(1).Select(s => s.Number))} and {item.Seasons[^1].Number} of {item.Title}", activity.Title);
        Assert.AreEqual(0, activity.BytesFreed, "without the media folder it can't know what came back");
        StringAssert.Contains(activity.Summary, "can't see the files");
        var left = app.Fakes.Titles.Single(t => !t.IsMovie && t.Title == item.Title);
        Assert.AreEqual(0, left.Seasons.Sum(s => s.OnDisk.Count));
        CollectionAssert.DoesNotContain(app.Fakes.Exclusions, left.DatabaseId, "Sonarr still gets what comes out later on");
    }

    [TestMethod]
    [DataRow(MediaKind.Movie)]
    [DataRow(MediaKind.Series)]
    public async Task What_only_Plex_knows_is_removed_there(MediaKind kind)
    {
        var (app, client) = await StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 60), withFiles: true);
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, kind)).Items.First(i => i.Server == "plex" && (kind == MediaKind.Movie || i.Seasons.Count > 1));

        app.Fakes.PlexAllowsRemoving = false;
        await RemoveAsync(client, (item.Id, null));
        var refused = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Failed, refused.Status);
        StringAssert.Contains(refused.Summary, "Allow media deletion");
        Assert.IsTrue(app.Fakes.Titles.Any(t => t.Title == item.Title));

        app.Fakes.PlexAllowsRemoving = true;
        var last = await app.LastActivityAsync();
        if (kind == MediaKind.Series)
        {
            await RemoveAsync(client, (item.Id, [item.Seasons[0].Number]));
            var season = (await app.FinishJobsAsync(last)).Single();
            Assert.AreEqual(ActivityStatus.Succeeded, season.Status, Describe([season]));
            Assert.AreEqual(0, app.Fakes.Titles.Single(t => t.Title == item.Title).Seasons.Single(s => s.Number == item.Seasons[0].Number).OnDisk.Count);
            Assert.IsTrue(app.Fakes.Titles.Single(t => t.Title == item.Title).SizeBytes > 0);
            last = season.Id;
        }

        await RemoveAsync(client, (item.Id, null));
        var removed = (await app.FinishJobsAsync(last)).Single();
        Assert.AreEqual(ActivityStatus.Succeeded, removed.Status, Describe([removed]));
        Assert.IsTrue(removed.BytesFreed > 0);
        Assert.IsFalse(app.Fakes.Titles.Any(t => t.Title == item.Title));
    }

    [TestMethod]
    public async Task An_excluded_title_can_not_be_removed()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr");
        (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { item.Id }, ruleId = 0 })).EnsureSuccessStatusCode();
        CollectionAssert.AreEqual(new[] { 0 }, (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.Id == item.Id).KeptFrom.ToArray());

        var refused = await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item) } });
        Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), item.Title);

        // Also when it was chosen before someone decided to keep it.
        await app.AddJobAsync(item.Id, null);
        await client.PostAsync("/api/duplicates/check", null); // Wakes up the worker.
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "was excluded by demo");
        Assert.AreEqual(0, app.Fakes.Changes.Count, string.Join(", ", app.Fakes.Changes));

        var kept = (await client.GetFromJsonAsync<JsonElement>("/api/kept/Movie")).EnumerateArray().Single();
        Assert.AreEqual((item.Title, "demo"), (kept.GetProperty("title").GetString(), kept.GetProperty("keptBy").GetString()));
        (await client.DeleteAsync($"/api/kept/{kept.GetProperty("id").GetInt32()}")).EnsureSuccessStatusCode();
        await RemoveAsync(client, (item.Id, null));
        await app.FinishJobsAsync();
        Assert.AreEqual(1, app.Fakes.Changes.Count(c => c.StartsWith("DELETE /radarr")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Nothing_goes_while_someone_is_watching_it(bool isManaged)
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t.IsMovie != isManaged && t.IsManaged == isManaged && t.SizeBytes > 0 && !app.Fakes.Titles.Any(other => other != t && other.Title == t.Title));
        app.Fakes.Playing.Add((title, FakeLibrary.People[1]));
        var id = await app.QueryAsync(db => db.MediaItems.Where(m => m.Title == title.Title && m.Kind == (isManaged ? MediaKind.Series : MediaKind.Movie)).Select(m => m.Id).SingleAsync());
        await RemoveAsync(client, (id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "is watching it right now");
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task Without_Seerr_it_does_not_start_so_nothing_is_done_halfway()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true } && app.Fakes.Requests.Any(r => r.Title == t && !r.IsDeclined));
        var id = await app.QueryAsync(db => db.MediaItems.Where(m => m.Title == title.Title && m.Kind == MediaKind.Movie).Select(m => m.Id).SingleAsync());
        app.Fakes.Faults["seerr"] = FakeFault.Down;
        await RemoveAsync(client, (id, null));
        Assert.AreEqual(ActivityStatus.Failed, (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles).Status);
        Assert.AreEqual(0, app.Fakes.Changes.Count, string.Join(", ", app.Fakes.Changes));
        Assert.IsTrue(app.Fakes.Titles.Contains(title));
    }

    [TestMethod]
    public async Task Another_title_with_the_same_number_stays()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr");
        // Someone started over with Radarr, so its numbers mean something else now.
        await app.ChangeAsync(async db =>
        {
            var stored = await db.MediaItems.SingleAsync(m => m.Id == item.Id);
            var other = await db.MediaItems.FirstAsync(m => m.Id != item.Id && m.ServiceConnectionId == stored.ServiceConnectionId);
            var number = other.ExternalId;
            db.AllMediaItems.Remove(other);
            await db.SaveChangesAsync();
            stored.ExternalId = number;
        });
        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "Not removed: ");
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public async Task It_only_removes_what_is_still_the_same_title(bool hasTmdb, bool isSame)
    {
        // The name says nothing when there is a number to compare, and without one the name decides.
        var (app, client) = await StartAsync();
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.First(i => i.Server == "sonarr" && i.TmdbId is not null == hasTmdb);
        var title = app.Fakes.Titles.Single(t => !t.IsMovie && t.DatabaseId == item.TvdbId);
        app.Fakes.Titles = app.Fakes.Titles.Select(t => t != title ? t : isSame ? t with { Title = "What it is called now", FolderName = t.Title } : hasTmdb ? t with { TmdbId = t.TmdbId + 1 } : t with { DatabaseId = t.DatabaseId + 5_000 }).ToList();
        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(isSame ? ActivityStatus.Succeeded : ActivityStatus.Failed, activity.Status, Describe([activity]));
        Assert.AreEqual(isSame, app.Fakes.Titles.All(t => t.IsMovie || t.Id != title.Id));
    }

    [TestMethod]
    public async Task A_rule_that_was_paused_or_removed_stops_what_was_waiting()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var ids = (await PreviewAsync(client, Idle)).Ids;
        foreach (var (mode, paused) in new[] { (RemovalMode.Auto, "Something was wrong"), (RemovalMode.Manual, null) })
        {
            var last = await app.LastActivityAsync();
            await app.ChangeAsync(async db =>
            {
                var rule = new TitleRule { Kind = MediaKind.Movie, Name = $"{mode}", FiltersJson = JsonSerializer.Serialize(Idle), Mode = mode, Auto = new AutoState { Confirmed = 1000, PausedBecause = paused } };
                db.TitleRules.Add(rule);
                await db.SaveChangesAsync();
                var item = await db.MediaItems.AsNoTracking().SingleAsync(m => m.Id == ids[0]);
                db.Jobs.Add(Jobs.JobQueue.Create(JobKind.RemoveTitle, new TitleRemover.Payload(item.Id, TitleKey.SeenOf(item), MediaKind.Movie, item.Title, null, rule.Id), "Remove it", "Test", "Schedule", TitleRules.GroupOf(rule.Id)));
            });
            await client.PostAsync("/api/duplicates/check", null);
            Assert.AreEqual("Not removed: it no longer matches the rule.", (await app.FinishJobsAsync(last)).Single(a => a.Kind == ActivityKind.Titles).Summary);
        }

        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task When_a_service_stops_the_rest_is_not_tried_one_by_one()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var ids = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Where(i => i.Server == "radarr").Take(6).Select(i => (i.Id, (int[]?)null)).ToArray();
        var before = await client.GetFromJsonAsync<Jobs.JobEndpoints.JobsDto>("/api/jobs", TestApp.Json);
        app.Fakes.Faults["radarr"] = FakeFault.Down;
        await RemoveAsync(client, ids);
        var activities = (await app.FinishJobsAsync()).Where(a => a.Kind == ActivityKind.Titles).ToList();
        Assert.AreEqual(2, activities.Count, Describe(activities));
        Assert.AreEqual(ActivityStatus.Failed, activities[0].Status);
        Assert.AreEqual("Cancel 5 other jobs", activities[1].Title);
        var after = await client.GetFromJsonAsync<Jobs.JobEndpoints.JobsDto>("/api/jobs", TestApp.Json);
        Assert.AreNotEqual(before!.Version, after!.Version, "a page sees that something was done, however fast it went");
        Assert.IsNull(before.Problem);
        Assert.AreEqual(activities[0].Title, after.Problem!.Title);
        StringAssert.StartsWith(after.Problem.Message, "radarr is unavailable (503).");
        Assert.AreEqual(ActivityStatus.Warning, activities[1].Status);
    }

    [TestMethod]
    public async Task A_job_that_was_interrupted_is_not_done_again()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Server == "radarr");
        await app.ChangeAsync(db =>
        {
            var job = TitleRules.CreateJob(MediaKind.Movie, item, null, null, "Test", "test", "test");
            job.StartedAt = DateTime.UtcNow;
            db.Jobs.Add(job);
            return Task.CompletedTask;
        });
        // The same thing the app does when it starts.
        var worker = app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Jobs.JobWorker>().Single();
        await worker.StopAsync(CancellationToken.None);
        await worker.StartAsync(CancellationToken.None);
        await app.FinishJobsAsync();
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task Two_services_in_the_same_folder_do_not_empty_it_for_each_other()
    {
        await using var app = await TestApp.StartAsync(withFiles: true);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "radarr");
        await app.SyncAsync();
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First();
        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual(ActivityStatus.Failed, activity.Status, Describe([activity]));
        StringAssert.Contains(activity.Summary, "is in the same folder, and radarr deletes the whole folder");
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task Everything_in_the_folder_of_a_movie_is_in_the_history()
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true } && app.Fakes.Torrents.All(torrent => torrent.Files.All(f => f.LibraryPath != t.MovieFile)));
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.Title == title.Title);
        var other = $"{app.Fakes.ToLocal(title.Folder)}/Director's cut.mkv";
        await File.WriteAllBytesAsync(other, new byte[5000]);
        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual((ActivityStatus.Succeeded, title.SizeBytes + 5000), (activity.Status, activity.BytesFreed), Describe([activity]));
        Assert.IsTrue(activity.Steps.Any(s => s.Path == other && s.Bytes == 5000 && s.Message.StartsWith("Also deleting this file")), Describe([activity]));
        Assert.IsFalse(File.Exists(other));
    }

    // Rules

    [TestMethod]
    public async Task A_rule_leaves_a_folder_alone_that_has_an_unknown_video_in_it()
    {
        var (app, client) = await StartAsync(withFiles: true);
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true });
        object filters = new { search = title.Title, requester = "any", ranges = new { age = new int?[] { 1, null } }, choices = new { } };
        var other = $"{app.Fakes.ToLocal(title.Folder)}/Director's cut.mkv";
        await File.WriteAllTextAsync(other, "another version of it");
        await File.WriteAllTextAsync($"{app.Fakes.ToLocal(title.Folder)}/{title.Title}-trailer.mkv", "this one is no reason");
        await ReadAsync(await SaveRuleAsync(client, filters, "Auto", (await PreviewAsync(client, filters)).Ids));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title == $"Remove {title.Title}");
        Assert.AreEqual(ActivityStatus.Failed, activity.Status, Describe([activity]));
        StringAssert.Contains(activity.Summary, "its folder also contains Director's cut.mkv, which is not in radarr.");
        Assert.IsTrue(File.Exists(other) && File.Exists(app.Fakes.ToLocal(title.MovieFile)));

        // The same message after every sync helps nobody.
        await app.SyncAsync();
        Assert.AreEqual(0, (await app.FinishJobsAsync(activity.Id)).Count(a => a.Kind == ActivityKind.Titles));
        StringAssert.Contains(await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastResult).SingleAsync()), "1 of them could not be removed earlier (see Activity)");
        File.Delete(other);
        app.Clock.Advance(TimeSpan.FromHours(25));
        await app.SyncAsync();
        await TestApp.WaitUntilAsync(() => Task.FromResult(!File.Exists(app.Fakes.ToLocal(title.MovieFile))), "a day later it tries again");
        await app.FinishJobsAsync();
    }

    [TestMethod]
    public async Task Turning_on_Auto_first_looks_whether_someone_watched_something_since()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var preview = await PreviewAsync(client, Idle);
        app.Clock.Advance(TimeSpan.FromMinutes(20));
        var saved = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => preview.Ids.Contains(i.Id) && i.Server == "radarr");
        var title = app.Fakes.Titles.Single(t => t.IsMovie && t.Title == saved.Title);
        app.Fakes.Plays.Add(new FakePlay(900_001, title, FakeLibrary.People[1], DateTime.UtcNow.AddMinutes(-5), 6000, 98, 0, 0));
        await ReadAsync(await SaveRuleAsync(client, Idle, "Auto", preview.Ids));
        await TestApp.WaitUntilAsync(async () => (await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastRunAt).SingleAsync())) is not null, "the rule runs after a sync");
        var activities = await app.FinishJobsAsync();
        Assert.IsTrue(activities.Any(a => a.Kind == ActivityKind.Sync && a.Reason == "Auto was turned on for the rule \"Old movies\"" && a.TriggeredBy == "demo"), Describe(activities.Where(a => a.Kind == ActivityKind.Sync)));
        Assert.AreEqual(preview.Ids.Count - 1, activities.Count(a => a.Kind == ActivityKind.Titles && a.Status == ActivityStatus.Succeeded), Describe(activities.Where(a => a.Kind == ActivityKind.Titles)));
        Assert.IsTrue(app.Fakes.Titles.Contains(title), "someone watched it a moment ago");
    }

    [TestMethod]
    public async Task What_someone_marked_as_watched_does_not_say_when_the_history_starts()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 5);
        fakes.Plays.RemoveAll(p => p.StoppedAt < DateTime.UtcNow.AddDays(-90));
        // A new installation gets back what was marked, with the old dates.
        var old = DateTime.UtcNow.AddYears(-3);
        var marked = fakes.Marked.Select(p => p with { StoppedAt = old }).ToList();
        fakes.Marked.Clear();
        fakes.Marked.AddRange(marked);
        Assert.IsTrue(marked.Count > 0);
        await using var app = await TestApp.StartAsync(fakes);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "plex", "tautulli");
        await app.SyncAsync();
        var start = (await app.GetLibraryAsync(client, MediaKind.Movie)).HistoryStartsAt;
        Assert.AreEqual(await app.QueryAsync(db => db.MediaPlays.Where(p => !p.IsMarked).MinAsync(p => p.WatchedAt)), start);
        Assert.IsTrue(start > DateTime.UtcNow.AddDays(-91), start.ToString());
        Assert.IsTrue((await PreviewAsync(client, Idle)).UncertainIds.Count > 5);

        // Of a second media server the history starts even later, and what is only on that one could have been watched there.
        await app.ChangeAsync(async db =>
        {
            var second = new ServiceConnection { Type = "plex", Name = "second", Url = "http://127.0.0.1:1", ServerId = "second" };
            db.ServiceConnections.Add(second);
            await db.SaveChangesAsync();
            db.MediaPlays.Add(new MediaPlay { ServiceConnectionId = second.Id, ExternalId = 1, Kind = MediaKind.Movie, Title = "Something", UserName = "Kim", Person = "Kim", WatchedAt = DateTime.UtcNow.AddDays(-10), PercentComplete = 100, Completed = true });
        });
        Assert.IsTrue((await app.GetLibraryAsync(client, MediaKind.Movie)).HistoryStartsAt > DateTime.UtcNow.AddDays(-11));
    }

    [TestMethod]
    [DataRow("tautulli", true, false, false)]
    [DataRow("plex", true, true, true)]
    [DataRow("radarr", true, true, true)]
    [DataRow("sonarr", false, true, true)]
    [DataRow("seerr", false, false, false)]
    [DataRow("qbittorrent", false, true, true)]
    [DataRow("nzbget", false, false, true)]
    public async Task Disconnecting_a_service_pauses_what_depends_on_it(string service, bool pausesRule, bool pausesTorrents, bool pausesLeftovers)
    {
        var (app, client) = await StartAsync(false, "qbittorrent", "nzbget");
        await using var _ = app;
        await app.ChangeAsync(async db =>
        {
            db.TitleRules.Add(new TitleRule { Kind = MediaKind.Movie, Name = "Old", FiltersJson = JsonSerializer.Serialize(Idle), Mode = RemovalMode.Auto, Auto = new AutoState { Confirmed = 1000 } });
            db.TrackerRules.Add(new TrackerRule { Tracker = "tracker.alpha.example", Mode = RemovalMode.Auto, Auto = new AutoState { Confirmed = 1000 } });
            var leftovers = await db.FeatureSettings.SingleOrDefaultAsync(f => f.Key == "leftovers") ?? db.FeatureSettings.Add(new FeatureSetting { Key = "leftovers", Enabled = true }).Entity;
            (leftovers.Mode, leftovers.Auto) = (RemovalMode.Auto, new AutoState { Confirmed = 1000 });
        });
        var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == service).Select(c => c.Id).SingleAsync());
        // What was already waiting doesn't happen either.
        var worker = app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Jobs.JobWorker>().Single();
        await worker.StopAsync(CancellationToken.None);
        var group = await app.QueryAsync(db => db.TitleRules.Select(r => TitleRules.GroupOf(r.Id)).SingleAsync());
        await app.ChangeAsync(db => Task.FromResult(db.Jobs.Add(Jobs.JobQueue.Create(JobKind.RemoveTitle, new TitleRemover.Payload(1, "test", MediaKind.Movie, "Something", null, 1), "Remove it", "Test", "Schedule", group))));
        (await client.DeleteAsync($"/api/services/{id}")).EnsureSuccessStatusCode();
        Assert.AreEqual(pausesRule ? 0 : 1, await app.QueryAsync(db => db.Jobs.CountAsync(j => j.GroupKey == group)));
        await worker.StartAsync(CancellationToken.None);
        await app.FinishJobsAsync();
        var rule = await app.QueryAsync(db => db.TitleRules.AsNoTracking().SingleAsync());
        var tracker = await app.QueryAsync(db => db.TrackerRules.AsNoTracking().SingleAsync());
        var feature = await app.QueryAsync(db => db.FeatureSettings.AsNoTracking().SingleAsync(f => f.Key == "leftovers"));
        Assert.AreEqual((pausesRule, pausesTorrents, pausesLeftovers), (rule.Auto.PausedBecause is not null, tracker.Auto.PausedBecause is not null, feature.Auto.PausedBecause is not null), rule.Auto.PausedBecause + tracker.Auto.PausedBecause);
        if (pausesRule) StringAssert.Contains(rule.Auto.PausedBecause, $"{service} was disconnected, so this rule may match different titles.");
        Assert.AreEqual(pausesRule || pausesLeftovers, (await app.ActivityTitlesAsync()).Contains("Pause automatic removal"));
        // The movie rule goes on when it doesn't need that service, and what is paused does nothing.
        Assert.IsFalse(app.Fakes.Changes.Any(change => (pausesRule && change.Contains("/movie/")) || (pausesTorrents && change.Contains("/torrents/delete"))), string.Join(", ", app.Fakes.Changes));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_new_season_makes_an_old_series_new_again(bool hasSonarr)
    {
        await using var app = await TestApp.StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 5, series: 30));
        var client = await app.LoginAsync();
        await app.AddServicesAsync(hasSonarr ? ["sonarr", "plex"] : ["plex"]);
        await app.SyncAsync();
        // Everything is old, except for the last season of one series.
        var title = app.Fakes.Titles.First(t => t is { IsMovie: false, IsManaged: true } && t.Seasons.Count(s => s.OnDisk.Count > 0) > 1);
        var (old, now) = (DateTime.UtcNow.AddDays(-900), DateTime.UtcNow.AddDays(-4));
        app.Fakes.Titles = app.Fakes.Titles.Select(t => t.IsMovie ? t : t with { AddedAt = old, Seasons = t.Seasons.Select(s => s with { AddedAt = old }).ToList() }).ToList();
        app.Fakes.Titles = app.Fakes.Titles.Select(t => t.Title != title.Title ? t : t with { Seasons = [.. t.Seasons.SkipLast(1), t.Seasons[^1] with { AddedAt = now, OnDisk = [.. t.Seasons[^1].OnDisk, 900], Episodes = 900, SizeBytes = t.Seasons[^1].FileBytes * (t.Seasons[^1].OnDisk.Count + 1) }] }).Select(t => t.IsMovie ? t : t with { SizeBytes = t.Seasons.Sum(s => s.SizeBytes) }).ToList();
        await app.ChangeAsync(db => db.MediaItems.ExecuteUpdateAsync(set => set.SetProperty(m => m.EpisodesVersion, (string?)null)));
        await app.SyncAsync();

        var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.Title == title.Title);
        Assert.AreEqual(0, (item.NewestEpisodeAt!.Value - now).TotalSeconds, 2);
        Assert.AreEqual((true, item.NewestEpisodeAt), (item.AddedAt < DateTime.UtcNow.AddDays(-800), item.LastAddedAt));
        object Older(int days) => new { search = "", requester = "any", ranges = new { age = new int?[] { days, null } }, choices = new { } };
        var found = await PreviewAsync(client, Older(365), MediaKind.Series);
        CollectionAssert.DoesNotContain(found.Ids.ToList(), item.Id);
        Assert.IsTrue(found.Ids.Count > 5, "the others are still old");
        var refused = await SaveRuleAsync(client, new { ranges = new { idle = new int?[] { 300, null } } }, "Auto", [], MediaKind.Series);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "Newest episode");
    }

    private static async Task<HttpResponseMessage> SaveRuleAsync(HttpClient client, object filters, string mode = "Manual", IEnumerable<int>? confirmed = null, MediaKind kind = MediaKind.Movie, int? id = null, string name = "Old movies")
    {
        var known = (await client.GetFromJsonAsync<LibraryDto>($"/api/library/{kind}", TestApp.Json))!.Items;
        var body = new { name, filters, mode, confirmed = confirmed?.Select(item => known.Single(i => i.Id == item).Seen).ToList() };
        return id is null ? await client.PostAsJsonAsync($"/api/title-rules/{kind}", body) : await client.PutAsJsonAsync($"/api/title-rules/{id}", body);
    }

    private static async Task<RemovalEndpoints.PreviewDto> PreviewAsync(HttpClient client, object filters, MediaKind kind = MediaKind.Movie, int? ruleId = null)
    {
        var answer = await client.PostAsJsonAsync($"/api/title-rules/{kind}/preview", new { filters, ruleId });
        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync<RemovalEndpoints.PreviewDto>(TestApp.Json))!;
    }

    private static async Task<RemovalEndpoints.RuleDto> ReadAsync(HttpResponseMessage answer)
    {
        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode, await answer.Content.ReadAsStringAsync());
        return (await answer.Content.ReadFromJsonAsync<RemovalEndpoints.RuleDto>(TestApp.Json))!;
    }

    [TestMethod]
    public async Task An_automatic_rule_removes_exactly_what_it_showed()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var library = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items;
        var now = app.Clock.GetUtcNow().UtcDateTime;
        var expected = library.Where(i => i.AddedAt < now.AddDays(-31) && (i.LastWatchedAt is null || i.LastWatchedAt < now.AddDays(-184))).ToList();
        var rule = await ReadAsync(await SaveRuleAsync(client, Idle));
        Assert.AreEqual(RemovalMode.Manual, rule.Mode, "everything starts on Manual");

        // One that no rule may touch, and one that only this rule has to leave alone.
        foreach (var (index, ruleId) in new[] { (0, 0), (1, rule.Id) }) (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { expected[index].Id }, ruleId })).EnsureSuccessStatusCode();
        var preview = await PreviewAsync(client, Idle, ruleId: rule.Id);
        CollectionAssert.AreEquivalent(expected.Skip(2).Select(i => i.Id).ToList(), preview.Ids.ToList());
        Assert.AreEqual((2, null, null), (preview.Kept, preview.Mistake, preview.Problem));
        CollectionAssert.Contains((await PreviewAsync(client, Idle)).Ids.ToList(), expected[1].Id, "another rule may still find it");
        await app.SyncAsync();
        Assert.AreEqual(0, app.Fakes.Changes.Count, "it is still Manual");

        rule = await ReadAsync(await SaveRuleAsync(client, Idle, "Auto", preview.Ids, id: rule.Id));
        var removed = (await app.FinishJobsAsync()).Where(a => a.Kind == ActivityKind.Titles).ToList();
        CollectionAssert.AreEquivalent(expected.Skip(2).Select(i => $"Remove {i.Title}").ToList(), removed.Select(a => a.Title).ToList(), "each title has an entry of its own");
        Assert.IsTrue(removed.All(a => a.Status == ActivityStatus.Succeeded && a.TriggeredBy == "Schedule" && a.Reason.StartsWith("Matches the rule \"Old movies\": ")), Describe(removed));
        CollectionAssert.AreEquivalent(library.Select(i => i.Id).Except(preview.Ids).ToList(), (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Select(i => i.Id).ToList());
        Assert.AreEqual(0, await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.Confirmed).SingleAsync()), "what someone agreed to is used up");

        await app.SyncAsync();
        Assert.AreEqual("Nothing to remove.", await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastResult).SingleAsync()));
    }

    [TestMethod]
    [DataRow("radarr", FakeFault.Down)]
    [DataRow("radarr", FakeFault.Empty)]
    [DataRow("plex", FakeFault.Down)]
    [DataRow("plex", FakeFault.Incomplete)]
    [DataRow("tautulli", FakeFault.Down)]
    [DataRow("tautulli", FakeFault.Empty)]
    [DataRow("tautulli", FakeFault.Incomplete)]
    [DataRow("tautulli", FakeFault.Dropped)]
    [DataRow("tautulli", FakeFault.Refused)]
    [DataRow("seerr", FakeFault.Down)]
    [DataRow("seerr", FakeFault.Incomplete)]
    public async Task An_automatic_rule_does_nothing_when_something_is_not_known(string service, FakeFault fault)
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        app.Fakes.Faults[service] = fault;
        await app.SyncAsync();
        var preview = await PreviewAsync(client, Idle);
        Assert.IsNotNull(preview.Problem);
        await ReadAsync(await SaveRuleAsync(client, Idle, "Auto", preview.Ids));
        await app.SyncAsync();
        await app.FinishJobsAsync();
        Assert.AreEqual(0, app.Fakes.Changes.Count, string.Join(", ", app.Fakes.Changes));
        StringAssert.StartsWith(await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastResult).SingleAsync()), "Skipped. The last sync of ");

        // It is no reason to stop for good: as soon as everything works again, so does the rule.
        app.Fakes.Faults.Clear();
        await app.SyncAsync();
        await app.FinishJobsAsync();
        Assert.IsTrue(app.Fakes.Changes.Count > 0);
    }

    [TestMethod]
    public async Task Without_anything_that_knows_who_watched_what_a_rule_does_nothing()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        var preview = await PreviewAsync(client, Idle);
        Assert.IsTrue(preview.Ids.Count > 0, "to Radarr alone everything looks as if nobody watched it");
        StringAssert.Contains(preview.Problem, "who watched what");
        StringAssert.Contains((await PreviewAsync(client, new { ranges = new { age = new int?[] { 30, null } }, choices = new { requestedBy = new[] { "(nobody)" } } })).Problem, "to know who requested what");
        await ReadAsync(await SaveRuleAsync(client, Idle, "Auto", preview.Ids));
        await app.FinishJobsAsync();
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task What_was_here_before_the_watch_history_starts_is_not_called_unwatched()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 5);
        // Plex was installed again three months ago, and doesn't know what was watched before that.
        fakes.Plays.RemoveAll(p => p.StoppedAt < DateTime.UtcNow.AddDays(-90));
        fakes.Marked.Clear();
        await using var app = await TestApp.StartAsync(fakes);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "plex");
        await app.SyncAsync();
        var preview = await PreviewAsync(client, Idle);
        Assert.IsTrue(preview.UncertainIds.Count > 5);
        var start = await app.QueryAsync(db => db.MediaPlays.MinAsync(p => p.WatchedAt));
        foreach (var item in (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Where(i => preview.Ids.Contains(i.Id))) Assert.IsTrue(item.LastWatchedAt is not null || item.AddedAt >= start, item.Title);
    }

    [TestMethod]
    public async Task A_rule_that_suddenly_finds_far_more_stops_and_asks()
    {
        await using var app = await TestApp.StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 120, series: 5));
        var client = await app.LoginAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();
        object Bigger(double size) => new { search = "", requester = "any", ranges = new { size = new double?[] { size, null }, age = new int?[] { 1, null } }, choices = new { } };
        var few = await PreviewAsync(client, Bigger(60));
        Assert.IsTrue(few.Ids.Count is > 0 and < 10, few.Ids.Count.ToString());
        var rule = await ReadAsync(await SaveRuleAsync(client, Bigger(60), "Auto", few.Ids));
        await app.FinishJobsAsync();
        var changes = app.Fakes.Changes.Count;

        // As if something is wrong with the sizes: suddenly everything is big.
        await app.ChangeAsync(db => db.TitleRules.ExecuteUpdateAsync(set => set.SetProperty(r => r.FiltersJson, JsonSerializer.Serialize(Bigger(1), JsonSerializerOptions.Web))));
        await app.SyncAsync();
        await app.FinishJobsAsync();
        Assert.AreEqual(changes, app.Fakes.Changes.Count);
        var paused = await app.QueryAsync(db => db.TitleRules.SingleAsync());
        StringAssert.Contains(paused.Auto.PausedBecause, "can be removed at once, which is more than usual");
        Assert.IsTrue(await app.QueryAsync(db => db.Activities.AnyAsync(a => a.Kind == ActivityKind.Titles && a.Status == ActivityStatus.Warning && a.Title == "Pause the rule \"Old movies\"")));

        // It only goes on after someone saw the list.
        Assert.IsNotNull((await ReadAsync(await SaveRuleAsync(client, Bigger(1), "Auto", id: rule.Id, name: "Old movies 2"))).PausedBecause, "another name doesn't start it again");
        var all = await PreviewAsync(client, Bigger(1), ruleId: rule.Id);
        Assert.IsNull((await ReadAsync(await SaveRuleAsync(client, Bigger(1), "Auto", all.Ids, id: rule.Id))).PausedBecause);
        await client.PutAsJsonAsync($"/api/title-rules/{rule.Id}", new { name = "Old movies", filters = Bigger(1), mode = "Manual" });
    }

    [TestMethod]
    public async Task A_person_that_protects_titles_may_not_disappear_unnoticed()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        object Not(string person) => new { search = "", requester = "any", ranges = new { age = new int?[] { 30, null } }, choices = new { notWatchedBy = new[] { person } } };
        Assert.IsNull((await PreviewAsync(client, Not("Kim"))).Mistake);
        StringAssert.Contains((await PreviewAsync(client, Not("Kimberly"))).Mistake, "Kimberly");

        await app.ChangeAsync(db =>
        {
            db.TitleRules.Add(new TitleRule { Kind = MediaKind.Movie, Name = "Not for Kim", FiltersJson = JsonSerializer.Serialize(Not("Kimberly")), Mode = RemovalMode.Auto, Auto = new AutoState { Confirmed = 1000 } });
            return Task.CompletedTask;
        });
        await app.SyncAsync();
        await app.FinishJobsAsync();
        Assert.AreEqual(0, app.Fakes.Changes.Count);
        StringAssert.Contains(await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.PausedBecause).SingleAsync()), "Kimberly");
    }

    [TestMethod]
    public async Task Someone_who_watches_it_in_time_saves_it()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var preview = await PreviewAsync(client, Idle);
        var saved = preview.Ids[0];
        await app.ChangeAsync(async db =>
        {
            var rule = new TitleRule { Kind = MediaKind.Movie, Name = "Old", FiltersJson = JsonSerializer.Serialize(Idle), Mode = RemovalMode.Auto, Auto = new AutoState { Confirmed = 1000 } };
            db.TitleRules.Add(rule);
            await db.SaveChangesAsync();
            var item = await db.MediaItems.AsNoTracking().SingleAsync(m => m.Id == saved);
            var source = await db.ServiceConnections.SingleAsync(c => c.Type == "tautulli");
            db.MediaPlays.Add(new MediaPlay { ServiceConnectionId = source.Id, ExternalId = 999_999, MediaItemId = saved, Kind = MediaKind.Movie, Title = item.Title, UserName = "Kim", Person = "Kim", WatchedAt = DateTime.UtcNow.AddHours(-1), PercentComplete = 100, Completed = true });
            db.Jobs.Add(Jobs.JobQueue.Create(JobKind.RemoveTitle, new TitleRemover.Payload(saved, TitleKey.SeenOf(item), MediaKind.Movie, item.Title, null, rule.Id), "Remove it", "Test", "Schedule", TitleRules.GroupOf(rule.Id)));
        });
        await client.PostAsync("/api/duplicates/check", null);
        var activity = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Titles);
        Assert.AreEqual("Not removed: it no longer matches the rule.", activity.Summary);
        Assert.AreEqual(0, app.Fakes.Changes.Count);
    }

    [TestMethod]
    public async Task Rules_that_could_go_wrong_are_refused()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        async Task Refused(object filters, string mode, string because, bool isConfirmed = true, IEnumerable<int>? confirmed = null)
        {
            var answer = await SaveRuleAsync(client, filters, mode, isConfirmed ? confirmed ?? [] : null);
            Assert.AreEqual(HttpStatusCode.BadRequest, answer.StatusCode);
            StringAssert.Contains(await answer.Content.ReadAsStringAsync(), because);
        }

        await Refused(new { }, "Auto", "Set at least one filter.");
        await Refused(new { ranges = new { idle = new int?[] { 300, null } } }, "Auto", "titles that nobody has had time to watch yet");
        await Refused(Idle, "Auto", "Review the list before you turn on Auto.", isConfirmed: false);
        await Refused(Idle, "Auto", "The list has changed: 1 title is new or different.", confirmed: (await PreviewAsync(client, Idle)).Ids.Skip(1));
        await Refused(new { ranges = new { somethingNew = new int?[] { 1, null } } }, "Manual", "somethingNew");
        await Refused(new { ranges = new { episodes = new int?[] { 1, null } } }, "Manual", "episodes");
        await Refused(new { choices = new { genre = "Drama" } }, "Manual", "genre");
        Assert.AreEqual(0, await app.QueryAsync(db => db.TitleRules.CountAsync()));

        await ReadAsync(await SaveRuleAsync(client, Idle));
        foreach (var name in new[] { " ", new string('a', 61) }) StringAssert.Contains(await (await SaveRuleAsync(client, Idle, name: name)).Content.ReadAsStringAsync(), "a name of at most 60 characters");
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { (await PreviewAsync(client, Idle)).Ids[0] }, ruleId = 12345 })).StatusCode, "there is no such rule");
        CollectionAssert.AreEqual(new[] { "Old movies" }, (await client.GetFromJsonAsync<List<RemovalEndpoints.RuleDto>>("/api/title-rules/Movie", TestApp.Json))!.Select(r => r.Name).ToList());
        Assert.AreEqual(0, (await client.GetFromJsonAsync<List<RemovalEndpoints.RuleDto>>("/api/title-rules/Series", TestApp.Json))!.Count, "each page has its own");
        var twice = await SaveRuleAsync(client, Idle, name: "old MOVIES");
        StringAssert.Contains(await twice.Content.ReadAsStringAsync(), "A rule with this name already exists");
    }

    [TestMethod]
    public async Task What_has_nothing_to_do_with_movies_does_not_stop_their_rule()
    {
        var (app, client) = await StartAsync(false, "qbittorrent", "nzbget");
        await using var _ = app;
        foreach (var service in new[] { "sonarr", "qbittorrent", "nzbget" }) app.Fakes.Faults[service] = FakeFault.Down;
        await app.SyncAsync();
        var preview = await PreviewAsync(client, Idle);
        Assert.IsNull(preview.Problem);
        await ReadAsync(await SaveRuleAsync(client, Idle, "Auto", preview.Ids));
        Assert.AreEqual(preview.Ids.Count, (await app.FinishJobsAsync()).Count(a => a.Kind == ActivityKind.Titles && a.Status == ActivityStatus.Succeeded));
        StringAssert.Contains((await PreviewAsync(client, Idle, MediaKind.Series)).Problem, "The last sync of sonarr failed.");
    }

    [TestMethod]
    [DataRow(MediaKind.Movie)]
    [DataRow(MediaKind.Series)]
    public async Task With_a_second_copy_the_request_stays(MediaKind kind)
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var item = (await app.GetLibraryAsync(client, kind)).Items.First(i => i.Requests.Count > 0 && i.SizeBytes > 0 && i.Server is "radarr" or "sonarr");
        await app.ChangeAsync(async db =>
        {
            var first = await db.MediaItems.AsNoTracking().SingleAsync(m => m.Id == item.Id);
            var second = new ServiceConnection { Type = first.Kind == MediaKind.Movie ? "radarr" : "sonarr", Name = "4K", Url = "http://127.0.0.1:1" };
            db.ServiceConnections.Add(second);
            await db.SaveChangesAsync();
            db.AllMediaItems.Add(new MediaItem { ServiceConnectionId = second.Id, ExternalId = 900, Kind = kind, Title = first.Title, SortTitle = first.SortTitle, TmdbId = first.TmdbId, TvdbId = first.TvdbId });
        });
        await RemoveAsync(client, (item.Id, null));
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title == $"Remove {item.Title}");
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, Describe([activity]));
        Assert.IsTrue(activity.Steps.Any(s => s.Message == "Kept the request in seerr, because you have another copy"), Describe([activity]));
        Assert.IsTrue(app.Fakes.Requests.Any(r => r.Title.Title == item.Title));
    }

    [TestMethod]
    public async Task Only_a_change_of_a_rule_is_in_the_history()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        async Task<int> CountAsync() => (await app.ActivityTitlesAsync()).Count(title => title.EndsWith("the rule \"Old movies\""));
        var rule = await ReadAsync(await SaveRuleAsync(client, Idle));
        Assert.AreEqual(1, await CountAsync());
        await ReadAsync(await SaveRuleAsync(client, Idle, id: rule.Id));
        Assert.AreEqual(1, await CountAsync(), "nothing changed");
        await ReadAsync(await SaveRuleAsync(client, Idle, "Auto", (await PreviewAsync(client, Idle)).Ids, id: rule.Id));
        Assert.AreEqual(2, await CountAsync());

        // What still waits when the rule goes, doesn't happen anymore.
        await TestApp.WaitUntilAsync(async () => (await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastRunAt).SingleAsync())) is not null, "the rule runs after a sync");
        await app.FinishJobsAsync();
        var worker = app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Jobs.JobWorker>().Single();
        await worker.StopAsync(CancellationToken.None);
        await app.ChangeAsync(async db =>
        {
            var item = await db.MediaItems.AsNoTracking().OrderBy(m => m.Id).FirstAsync();
            db.Jobs.Add(Jobs.JobQueue.Create(JobKind.RemoveTitle, new TitleRemover.Payload(item.Id, TitleKey.SeenOf(item), item.Kind, item.Title, null, rule.Id), "Remove it", "Test", "Schedule", TitleRules.GroupOf(rule.Id)));
        });
        (await client.DeleteAsync($"/api/title-rules/{rule.Id}")).EnsureSuccessStatusCode();
        Assert.IsFalse(await app.QueryAsync(db => db.Jobs.AnyAsync()));
    }

    [TestMethod]
    public async Task Removing_a_rule_removes_nothing_else()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        var rule = await ReadAsync(await SaveRuleAsync(client, Idle));
        (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { (await PreviewAsync(client, Idle)).Ids[0] }, ruleId = rule.Id })).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/title-rules/{rule.Id}")).EnsureSuccessStatusCode();
        await app.SyncAsync();
        await app.FinishJobsAsync();
        Assert.AreEqual((0, 0, 0), (app.Fakes.Changes.Count, await app.QueryAsync(db => db.TitleRules.CountAsync()), await app.QueryAsync(db => db.KeptTitles.CountAsync())));
    }
}
