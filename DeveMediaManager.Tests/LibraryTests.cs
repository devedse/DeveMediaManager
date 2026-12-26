using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Library;
using DeveMediaManager.Services;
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
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, string.Join("\n", activity.Steps.Select(s => s.Message)));

        foreach (var kind in Enum.GetValues<MediaKind>())
        {
            var library = await client.GetFromJsonAsync<LibraryDto>($"/api/library/{kind}", TestApp.Json);
            var expected = app.Fakes.Titles.Where(t => t.IsMovie == (kind == MediaKind.Movie)).ToList();
            Assert.AreEqual(expected.Count, library!.Items.Count);
            Assert.AreEqual(expected.Sum(t => t.SizeBytes), library.Items.Sum(i => i.SizeBytes));

            foreach (var title in expected)
            {
                var item = library.Items.Single(i => i.Title == title.Title && i.Year == title.Year);
                var plays = app.Fakes.Plays.Where(p => p.Title == title).ToList();
                CollectionAssert.AreEquivalent(plays.Select(p => p.User).Distinct().ToList(), item.Watchers.Select(w => w.User).ToList(), title.Title);
                Assert.AreEqual(plays.Count, item.PlayCount, title.Title);
                CollectionAssert.AreEqual(app.Fakes.Requests.Where(r => r.Title == title).Select(r => r.User).ToList(), item.Requests.Select(r => r.User).ToList(), title.Title);
                Assert.AreEqual(title.Seasons.Count, item.Seasons.Count);
            }
        }

        // What was watched but is gone from the library still counts as watched.
        Assert.IsTrue(await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.MediaItemId == null)));
        Assert.AreEqual(app.Fakes.Plays.Count, await app.QueryAsync(db => db.MediaPlays.CountAsync()));

        var again = await app.SyncAsync();
        StringAssert.Contains(again.Summary, "0 new, 0 gone, 0 new plays");
    }

    [TestMethod]
    public async Task A_renamed_person_stays_one_person()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();
        var people = await PeopleAsync(app);
        await app.QueryAsync(async db =>
        {
            var latest = await db.MediaPlays.Where(p => p.AccountName == "alex_plex").MaxAsync(p => p.WatchedAt);
            return await db.MediaPlays.Where(p => p.AccountName == "alex_plex" && p.WatchedAt < latest).ExecuteUpdateAsync(set => set.SetProperty(p => p.UserName, "Old name"));
        });

        await app.SyncAsync();

        CollectionAssert.AreEqual(people, await PeopleAsync(app));

        static Task<List<string>> PeopleAsync(TestApp app) => app.QueryAsync(db => db.MediaPlays.Select(p => p.UserName).Distinct().OrderBy(name => name).ToListAsync());
    }

    [TestMethod]
    public async Task An_outage_keeps_what_is_known()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync(Sources);
        await app.SyncAsync();
        var before = await CountAsync(app);

        await app.BreakServicesAsync();
        var activity = await app.SyncAsync();

        Assert.AreEqual(ActivityStatus.Warning, activity.Status);
        Assert.AreEqual(Sources.Length, activity.Steps.Count(s => s.Level == ActivityLevel.Error));
        Assert.AreEqual(before, await CountAsync(app));

        static Task<(int, int, int)> CountAsync(TestApp app) => app.QueryAsync(async db =>
            (await db.MediaItems.CountAsync(), await db.MediaPlays.CountAsync(p => p.MediaItemId != null), await db.MediaRequests.CountAsync()));
    }

    [TestMethod]
    public async Task Titles_that_disappear_are_removed_and_logged()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        await app.QueryAsync(async db =>
        {
            var service = await db.ServiceConnections.SingleAsync();
            db.MediaItems.Add(new MediaItem { Kind = MediaKind.Movie, ServiceConnectionId = service.Id, ExternalId = 99_999, Title = "Old Movie", SortTitle = "old movie", SizeBytes = 5 });
            return await db.SaveChangesAsync();
        });

        var activity = await app.SyncAsync();

        StringAssert.Contains(activity.Summary, "0 new, 1 gone");
        Assert.IsTrue(activity.Steps.Any(s => s.Message.Contains("Old Movie") && s.Bytes == 5));
    }

    [TestMethod]
    public async Task Posters_come_through_the_app()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        var id = await app.QueryAsync(db => db.MediaItems.Select(m => m.Id).FirstAsync());

        var poster = await client.GetAsync($"/api/library/items/{id}/poster");
        Assert.AreEqual("image/svg+xml", poster.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/api/library/items/99999/poster")).StatusCode);
    }

    [TestMethod]
    public void Plays_are_only_linked_when_it_is_certain()
    {
        var matcher = new MediaMatcher(
            [Movie(1, "Silver & Gold", 1994, 10), Movie(2, "Twins", 1988, 20), Movie(3, "Twins", 1988, 21), Movie(4, "Remake", 1960, 30), Movie(5, "Remake", 2020, 31)],
            [new MediaServerEntry(MediaKind.Movie, "500", "Zwillinge", 1988, 21, null, null, null)]);

        Assert.AreEqual(3, matcher.FindPlayed(MediaKind.Movie, "500", "Zwillinge", 1988), "by the id of the media server");
        Assert.AreEqual(1, matcher.FindPlayed(MediaKind.Movie, "old", "Silver and gold!", 1995), "by title, a year off");
        Assert.AreEqual(5, matcher.FindPlayed(MediaKind.Movie, "old", "Remake", 2020), "the year decides");
        Assert.IsNull(matcher.FindPlayed(MediaKind.Movie, "old", "Twins", 1988), "two candidates");
        Assert.IsNull(matcher.FindPlayed(MediaKind.Series, "500", "Remake", 2020), "another kind");
    }

    [TestMethod]
    public void Episodes_count_once_however_often_they_were_watched()
    {
        var now = new DateTime(2026, 3, 15, 12, 0, 0, DateTimeKind.Utc);
        var item = new MediaItem { Title = "Paper Tide", SortTitle = "paper tide", Kind = MediaKind.Series, ServiceConnection = new ServiceConnection { Type = "sonarr", Name = "Sonarr", Url = "" } };
        var dto = LibraryQuery.ToDto(item, [Play(1, 1, now, true), Play(1, 1, now.AddDays(-1), true), Play(1, 2, now.AddDays(-2), false), Play(2, 1, now.AddYears(-1), true), Play(2, 1, now.AddMonths(-11), true)], now);

        var watcher = dto.Watchers.Single();
        Assert.AreEqual(2, watcher.Completed);
        CollectionAssert.AreEqual(new[] { (1, 1), (2, 1) }, watcher.Seasons.Select(s => (s.Number, s.Completed)).ToList());
        Assert.AreEqual(now, dto.LastWatchedAt);
        CollectionAssert.AreEqual(new[] { 30, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 90 }, dto.MonthlyMinutes.ToList(), "a year ago falls outside the 12 months");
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

    private static MediaItem Movie(int id, string title, int year, int tmdbId) => new() { Id = id, Kind = MediaKind.Movie, Title = title, SortTitle = title, Year = year, TmdbId = tmdbId };

    private static MediaPlay Play(int season, int episode, DateTime at, bool completed) => new()
    {
        Kind = MediaKind.Series, Title = "Paper Tide", UserName = "Alex", SeasonNumber = season, EpisodeNumber = episode, WatchedAt = at, Completed = completed, DurationSeconds = 1800, PercentComplete = completed ? 100 : 30
    };
}
