using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

/// <summary>
/// Everything around the app changes: a disk is away for a moment, someone installs a service again or connects a new one.
/// None of that may make a rule remove something that nobody saw in its list.
/// </summary>
[TestClass]
public class CautionTests
{
    private const long Gigabyte = 1L << 30;
    private static readonly object Idle = FiltersOf(183);

    private static object FiltersOf(int idle, object? choices = null) => new { search = "", requester = "any", ranges = new { idle = new int?[] { idle, null }, age = new int?[] { 30, null } }, choices = choices ?? new { } };

    private static async Task<(TestApp App, HttpClient Client)> StartAsync(FakeLibrary fakes, bool withFiles, params string[] services)
    {
        var app = await TestApp.StartAsync(fakes, withFiles);
        var client = await app.LoginAsync();
        await app.AddServicesAsync(services);
        await app.SyncAsync();
        return (app, client);
    }

    /// <summary>Movies or series that Radarr and Sonarr know, with a watch history that goes back far enough.</summary>
    private static FakeLibrary Create(DateTime now, int movies, int series)
    {
        var fakes = FakeLibrary.Create(now, movies, series);
        fakes.Titles = fakes.Titles.Where(t => t.IsManaged).ToList();
        fakes.Marked.Clear();
        var gone = new FakeTitle(9_999, movies > 0, true, "Something That Is Gone", 1990, 9_999_999, 1, false, false, now.AddDays(-900), [], [], [], "English", 5, 90, "", "");
        fakes.Plays.Add(new FakePlay(999_999, gone, FakeLibrary.People[4], now.AddDays(-600), 6000, 98, movies > 0 ? 0 : 1, movies > 0 ? 0 : 1));
        return fakes;
    }

    private static List<FakeTitle> OldOnes(FakeLibrary fakes, DateTime now) => fakes.Titles.Where(t => t.AddedAt < now.AddDays(-400) && t.Seasons.All(s => s.AddedAt is null)).ToList();

    private static void SetPlays(FakeLibrary fakes, FakeTitle title, params FakePlay[] plays)
    {
        fakes.Plays.RemoveAll(p => p.Title.Id == title.Id && p.Title.IsMovie == title.IsMovie);
        fakes.Plays.AddRange(plays);
    }

    private static async Task<RemovalEndpoints.PreviewDto> PreviewAsync(HttpClient client, object filters, MediaKind kind = MediaKind.Movie) =>
        (await (await client.PostAsJsonAsync($"/api/title-rules/{kind}/preview", new { filters })).Content.ReadFromJsonAsync<RemovalEndpoints.PreviewDto>(TestApp.Json))!;

    /// <summary>Looks at the list and turns on Auto, the way the page does.</summary>
    private static async Task TurnOnAsync(TestApp app, HttpClient client, object filters, MediaKind kind = MediaKind.Movie, string name = "Old")
    {
        var confirmed = await app.ConfirmAsync(client, kind, (await PreviewAsync(client, filters, kind)).Ids);
        var answer = await client.PostAsJsonAsync($"/api/title-rules/{kind}", new { name, filters, mode = "Auto", confirmed });
        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode, await answer.Content.ReadAsStringAsync());
    }

    private static async Task<string> WhyAsync(TestApp app) =>
        string.Join("\n", (await app.QueryAsync(db => db.Activities.Where(a => a.Kind != ActivityKind.Sync).Select(a => $"{a.Status} {a.Title}: {a.Summary} [{a.Reason}] freed {a.BytesFreed}").ToListAsync()))
            .Concat(await app.QueryAsync(db => db.TitleRules.Select(r => $"{r.Name}: confirmed {r.Auto.Confirmed}, {r.Auto.LastResult} {r.Auto.PausedBecause}").ToListAsync())));

    private static Task<string?> PausedAsync(TestApp app) => app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.PausedBecause).SingleAsync());

    private static async Task SyncAndFinishAsync(TestApp app)
    {
        await app.SyncAsync();
        await app.FinishJobsAsync();
    }

    [TestMethod]
    [DataRow(true, DisplayName = "everything is gone from Plex")]
    [DataRow(false, DisplayName = "one of its disks is gone")]
    public async Task What_Plex_does_not_show_is_not_called_unwatched(bool isEverything)
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var title = OldOnes(fakes, now)[0];
        // Plex is set to another language, so its name for the movie is not the one Radarr has.
        SetPlays(fakes, title, new FakePlay(900_001, title with { Title = "Le Vieux Port" }, FakeLibrary.People[1], now.AddDays(-3), 6000, 98, 0, 0));
        var (app, client) = await StartAsync(fakes, false, "radarr", "plex", "tautulli");
        await using var _ = app;
        async Task<LibraryItemDto> ItemAsync() => (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.Title == title.Title);
        Assert.IsNotNull((await ItemAsync()).LastWatchedAt);
        await TurnOnAsync(app, client, Idle);
        await app.FinishJobsAsync();

        // The disk of the Plex server is gone for a moment. Everything on it goes to the trash there, and its history stays.
        if (isEverything) fakes.Titles = [.. fakes.Titles, title with { Id = 7_000, IsManaged = false, Title = "Our Holiday", DatabaseId = 7_000_000, AddedAt = now }];
        fakes.Titles = fakes.Titles.Select(t => t with { IsInPlexTrash = t.Id != 7_000 && (isEverything || t.Id == title.Id) }).ToList();
        await SyncAndFinishAsync(app);
        Assert.IsTrue(fakes.Titles.Any(t => t.Id == title.Id), "someone watched it three days ago:\n" + await WhyAsync(app));
        var item = await ItemAsync();
        Assert.AreEqual(Doubt.NotInServer, item.Doubt);
        CollectionAssert.Contains((await PreviewAsync(client, Idle)).UncertainIds.ToList(), item.Id);
        CollectionAssert.Contains((await PreviewAsync(client, new { search = "", requester = "any", ranges = new { age = new int?[] { 30, null } }, choices = new { } })).Ids.ToList(), item.Id, "without a filter about watching it doesn't matter");

        fakes.Titles = fakes.Titles.Select(t => t with { IsInPlexTrash = false }).ToList();
        await SyncAndFinishAsync(app);
        Assert.IsNull((await ItemAsync()).Doubt, "the disk is back");
        Assert.IsNotNull((await ItemAsync()).LastWatchedAt);
    }

    [TestMethod]
    public async Task A_series_that_Plex_takes_for_another_one_is_not_called_unwatched()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 0, series: 25);
        var (watched, other) = (OldOnes(fakes, now)[0], OldOnes(fakes, now)[1]);
        SetPlays(fakes, watched, new FakePlay(900_001, watched, FakeLibrary.People[1], now.AddDays(-1), 3000, 98, 1, 1));
        SetPlays(fakes, other, new FakePlay(900_002, other, FakeLibrary.People[2], now.AddDays(-5), 3000, 98, 1, 1));
        var (app, client) = await StartAsync(fakes, false, "sonarr", "plex", "tautulli");
        await using var _ = app;
        await TurnOnAsync(app, client, Idle, MediaKind.Series);
        await app.FinishJobsAsync();
        fakes.Titles = fakes.Titles.Select(t => t.Id == watched.Id ? t with { NumberInPlex = other.DatabaseId } : t).ToList();
        await SyncAndFinishAsync(app);
        Assert.IsTrue(fakes.Titles.Any(t => t.Id == watched.Id), "someone watched it yesterday:\n" + await WhyAsync(app));
    }

    [TestMethod]
    public async Task When_two_titles_have_the_same_name_neither_is_called_unwatched()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 0, series: 25);
        var (first, second) = (OldOnes(fakes, now)[0], OldOnes(fakes, now)[1]);
        (first, second) = (first with { Title = "Copper Ship", Year = 1999 }, second with { Title = "Copper Ship (2023)", Year = 2023 });
        fakes.Titles = fakes.Titles.Select(t => t.Id == first.Id ? first : t.Id == second.Id ? second : t).ToList();
        SetPlays(fakes, first);
        // Plex gave the series a new id since, so only the name of what someone watched is left.
        SetPlays(fakes, second, new FakePlay(900_001, first with { Id = 8_888 }, FakeLibrary.People[1], now.AddDays(-9), 3000, 98, 1, 1));
        var (app, client) = await StartAsync(fakes, false, "sonarr", "plex", "tautulli");
        await using var _ = app;
        var both = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Where(i => i.Title.StartsWith("Copper Ship")).ToList();
        CollectionAssert.AreEqual(new[] { Doubt.LoosePlays, Doubt.LoosePlays }, both.Select(i => i.Doubt).ToList());
        var preview = await PreviewAsync(client, Idle, MediaKind.Series);
        Assert.IsTrue(both.All(item => preview.UncertainIds.Contains(item.Id) && !preview.Ids.Contains(item.Id)));
    }

    [TestMethod]
    public async Task Without_Plex_a_rule_about_watching_does_nothing()
    {
        var now = DateTime.UtcNow;
        var (app, client) = await StartAsync(Create(now, movies: 40, series: 0), false, "radarr", "tautulli");
        await using var _ = app;
        StringAssert.Contains((await PreviewAsync(client, Idle)).Problem, "Connect it on the Services page.");
        await TurnOnAsync(app, client, Idle);
        await SyncAndFinishAsync(app);
        StringAssert.StartsWith(await app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastResult).SingleAsync()), "Skipped. Plex");
        Assert.AreEqual(0, app.Fakes.Changes.Count(change => change.StartsWith("DELETE")));
    }

    [TestMethod]
    [DataRow(MediaKind.Movie)]
    [DataRow(MediaKind.Series)]
    public async Task A_service_that_was_installed_again_does_not_mix_up_who_watched_what(MediaKind kind)
    {
        var now = DateTime.UtcNow;
        var isMovie = kind == MediaKind.Movie;
        var fakes = Create(now, isMovie ? 40 : 0, isMovie ? 0 : 25);
        fakes.Titles = fakes.Titles.Take(9).ToList();
        fakes.Plays.Clear();
        foreach (var (title, i) in fakes.Titles.Select((t, i) => (t, i))) fakes.Plays.Add(new FakePlay(900_001 + i, title, FakeLibrary.People[1], now.AddDays(-10 * (i + 1)), 6000, 98, isMovie ? 0 : 1, isMovie ? 0 : 1));
        var (app, client) = await StartAsync(fakes, false, isMovie ? "radarr" : "sonarr", "tautulli");
        await using var _ = app;
        async Task<List<string>> ReadAsync() => (await app.GetLibraryAsync(client, kind)).Items.OrderBy(i => i.Title).Select(i => $"{i.Title} {i.LastWatchedAt:d}").ToList();
        var before = await ReadAsync();
        Assert.AreEqual(9, before.Count);

        // Its database is new, so it counts from 1 again, in another order.
        var count = fakes.Titles.Max(t => t.Id) + fakes.Titles.Min(t => t.Id);
        fakes.Titles = fakes.Titles.Select(t => t with { Id = count - t.Id, AddedAt = now }).ToList();
        await app.SyncAsync();
        CollectionAssert.AreEqual(before, await ReadAsync());
        Assert.IsTrue((await app.GetLibraryAsync(client, kind)).Items.All(i => i.AddedAt > now.AddDays(-1)), "that is what it says itself, and nothing knows better");
    }

    [TestMethod]
    public async Task With_a_new_service_someone_has_to_look_again()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var home = fakes.Titles[0] with { Id = 7_000, IsManaged = false, Title = "Our Holiday", DatabaseId = 7_000_000, AddedAt = now.AddDays(-900), Root = "/media/home-videos" };
        fakes.Titles = [.. fakes.Titles.Take(8), home];
        fakes.Plays.RemoveAll(p => p.Id != 999_999);
        foreach (var (title, i) in fakes.Titles.Where(t => t.IsManaged).Select((t, i) => (t, i))) fakes.Plays.Add(new FakePlay(900_001 + i, title, FakeLibrary.People[1], now.AddDays(-4), 6000, 98, 0, 0));
        var (app, client) = await StartAsync(fakes, false, "radarr", "tautulli");
        await using var _ = app;
        await TurnOnAsync(app, client, Idle);
        Assert.IsNull(await PausedAsync(app));

        (await app.ConnectAsync(client, "plex")).EnsureSuccessStatusCode();
        await TestApp.WaitUntilAsync(async () => await app.QueryAsync(db => db.ServiceConnections.AnyAsync(c => c.Type == "plex" && c.SyncedAt != null)), "Plex is read");
        await SyncAndFinishAsync(app);
        CollectionAssert.Contains(fakes.Titles, home, "nobody ever saw it in the list of the rule:\n" + await WhyAsync(app));
        StringAssert.StartsWith(await PausedAsync(app), "Plex was connected, so this rule may match different titles.");
        Assert.HasCount(1, (await PreviewAsync(client, Idle)).Ids, "and now they can see it");
    }

    [TestMethod]
    [DataRow("radarr", "The address of radarr was changed, so this rule may match different titles.")]
    [DataRow("seerr", null, DisplayName = "the rule isn't about requests")]
    [DataRow("plex", null, DisplayName = "it says that it is the same server")]
    public async Task With_another_address_someone_has_to_look_again(string type, string? expected)
    {
        var now = DateTime.UtcNow;
        var (app, client) = await StartAsync(Create(now, movies: 40, series: 0), false, "radarr", "plex", "tautulli", "seerr");
        await using var _ = app;
        await TurnOnAsync(app, client, Idle);
        await app.FinishJobsAsync();
        var connection = await app.QueryAsync(db => db.ServiceConnections.AsNoTracking().SingleAsync(c => c.Type == type));
        async Task SaveAsync(string url) => (await client.PutAsJsonAsync($"/api/services/{connection.Id}", new { type, name = type, url, apiKey = FakeServiceEndpoints.Secret })).EnsureSuccessStatusCode();
        await SaveAsync(connection.Url);
        Assert.IsNull(await PausedAsync(app), "nothing changed");
        await SaveAsync(connection.Url.Contains("127.0.0.1") ? connection.Url.Replace("127.0.0.1", "localhost") : connection.Url.Replace("localhost", "127.0.0.1"));
        var paused = await PausedAsync(app);
        if (expected is null) Assert.IsNull(paused);
        else StringAssert.StartsWith(paused, expected);
        await app.SyncAsync();
    }

    [TestMethod]
    public async Task Another_idea_of_what_counts_as_watched_has_to_be_seen_first()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var title = OldOnes(fakes, now)[0];
        SetPlays(fakes, title, new FakePlay(900_001, title, FakeLibrary.People[1], now.AddDays(-2), 3000, 40, 0, 0));
        var (app, client) = await StartAsync(fakes, false, "radarr", "plex", "tautulli");
        await using var _ = app;
        await TurnOnAsync(app, client, Idle);
        await TurnOnAsync(app, client, new { search = "", requester = "any", ranges = new { age = new int?[] { 100_000, null } }, choices = new { } }, name: "Very old");
        await app.FinishJobsAsync();
        (await client.PutAsJsonAsync("/api/features/series", new { enabled = true, minimumPercent = 50 })).EnsureSuccessStatusCode();
        Assert.AreEqual(2, await app.QueryAsync(db => db.TitleRules.CountAsync(r => r.Auto.PausedBecause == null)), "that is about series");
        (await client.PutAsJsonAsync("/api/features/movies", new { enabled = true, minimumPercent = 50 })).EnsureSuccessStatusCode();
        await SyncAndFinishAsync(app);
        Assert.IsTrue(fakes.Titles.Any(t => t.Id == title.Id), "someone was halfway two days ago:\n" + await WhyAsync(app));
        var paused = await app.QueryAsync(db => db.TitleRules.OrderBy(r => r.Id).Select(r => r.Auto.PausedBecause).ToListAsync());
        StringAssert.StartsWith(paused[0], "The setting for what counts as watched was changed");
        Assert.IsNull(paused[1], "this one has nothing to do with it");
    }

    [TestMethod]
    public async Task When_partly_used_torrents_may_go_sooner_someone_has_to_look_again()
    {
        var (app, client) = await StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15), true, "radarr", "sonarr", "plex", "qbittorrent");
        await using var _ = app;
        async Task SetSizeAsync(double size)
        {
            (await client.PutAsJsonAsync("/api/features/torrents", new { enabled = true, options = new { partlyUsedGigabytes = size } })).EnsureSuccessStatusCode();
            await app.FinishJobsAsync();
        }

        await SetSizeAsync(5_000);
        var tracker = (await app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Use == TorrentUse.PartlyInUse && !t.MayBeOnlyCopy).ToListAsync()))[0].Tracker!;
        foreach (var mode in new[] { "Manual", "Auto" })
        {
            var confirmed = (await app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Tracker == tracker && t.CanGo).ToListAsync())).Select(TorrentJudge.SeenOf).ToList();
            (await client.PutAsJsonAsync("/api/torrents/rules", new { tracker, mode, minimumDays = 0, minimumRatio = (double?)null, confirmed })).EnsureSuccessStatusCode();
            await app.FinishJobsAsync();
        }

        Task<string?> WhyPausedAsync() => app.QueryAsync(db => db.TrackerRules.Select(r => r.Auto.PausedBecause).SingleAsync());
        await SetSizeAsync(10_000);
        Assert.IsNull(await WhyPausedAsync(), "less can go now");
        var before = app.Fakes.Torrents.Count;
        await SetSizeAsync(0);
        Assert.AreEqual(before, app.Fakes.Torrents.Count, "nobody saw these in the list");
        StringAssert.StartsWith(await WhyPausedAsync(), "The setting for partly used torrents was changed");
    }

    [TestMethod]
    public async Task With_other_folders_someone_has_to_look_again()
    {
        var (app, client) = await StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15), true, "radarr", "sonarr", "plex", "qbittorrent", "nzbget");
        await using var _ = app;
        await app.ChangeAsync(async db =>
        {
            db.TrackerRules.Add(new TrackerRule { Tracker = "tracker.alpha.example", MinimumDays = 5_000, Mode = RemovalMode.Auto });
            var leftovers = await db.FeatureSettings.SingleOrDefaultAsync(f => f.Key == "leftovers") ?? db.FeatureSettings.Add(new FeatureSetting { Key = "leftovers", Enabled = true }).Entity;
            leftovers.Mode = RemovalMode.Auto;
        });
        var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "radarr").Select(c => c.Id).SingleAsync());
        (await client.PutAsJsonAsync($"/api/folders/{id}", new[] { new { service = "/media/movies", here = $"{app.MediaDirectory}/library/movies" } })).EnsureSuccessStatusCode();
        const string Expected = "The folder mappings of radarr were changed, so different {0} may be removed. Review the list before turning Auto back on.";
        Assert.AreEqual(string.Format(Expected, "torrents"), await app.QueryAsync(db => db.TrackerRules.Select(r => r.Auto.PausedBecause).SingleAsync()));
        Assert.AreEqual(string.Format(Expected, "leftovers"), await app.QueryAsync(db => db.FeatureSettings.Where(f => f.Key == "leftovers").Select(f => f.Auto.PausedBecause).SingleAsync()));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.DeleteAsync("/api/folders")).StatusCode, "it can't go on without a folder that is there");
    }

    [TestMethod]
    public async Task What_went_through_another_rule_is_no_longer_agreed_to()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 150, series: 0);
        fakes.Titles = fakes.Titles.Select(t => t with { AddedAt = now.AddDays(-500) }).ToList();
        fakes.Plays.RemoveAll(p => p.Id != 999_999);
        foreach (var (title, i) in fakes.Titles.Select((t, i) => (t, i)).Skip(60)) fakes.Plays.Add(new FakePlay(i + 1, title, FakeLibrary.People[i % 5], now.AddDays(-20), 6000, 98, 0, 0));
        var (app, client) = await StartAsync(fakes, false, "radarr", "plex", "tautulli");
        await using var _ = app;
        // Two rules that find the same. Someone saw both lists before the first one started.
        await app.ChangeAsync(db => db.ServiceConnections.ExecuteUpdateAsync(set => set.SetProperty(c => c.SyncProblem, "It is restarting.")));
        await TurnOnAsync(app, client, Idle, name: "Not watched for half a year");
        await TurnOnAsync(app, client, FiltersOf(365), name: "Not watched for a year");
        await SyncAndFinishAsync(app);
        var left = fakes.Plays.Count - 1;
        Assert.AreEqual(left, fakes.Titles.Count, "everything that was agreed to is gone:\n" + await WhyAsync(app));

        // Later on someone removes a person from Tautulli and Plex, with everything that person watched.
        Assert.IsGreaterThan(12, fakes.Plays.RemoveAll(p => p.Person == FakeLibrary.People[1]));
        await SyncAndFinishAsync(app);
        Assert.AreEqual(left, fakes.Titles.Count, "far more than normal suddenly looks unwatched:\n" + await WhyAsync(app));
        Assert.AreEqual(2, await app.QueryAsync(db => db.TitleRules.CountAsync(r => r.Auto.PausedBecause != null && r.Auto.Confirmed == 0)));
    }

    [TestMethod]
    [DataRow(MediaKind.Movie, false)]
    [DataRow(MediaKind.Series, false)]
    [DataRow(MediaKind.Series, true, DisplayName = "Plex takes it for something else, so only its folder is the same")]
    public async Task A_tag_still_protects_what_Radarr_or_Sonarr_lost(MediaKind kind, bool hasOtherName)
    {
        var now = DateTime.UtcNow;
        var isMovie = kind == MediaKind.Movie;
        var fakes = Create(now, isMovie ? 40 : 0, isMovie ? 0 : 25);
        var (tagged, other) = (OldOnes(fakes, now)[0], OldOnes(fakes, now)[1]);
        var recent = fakes.Titles.First(t => t.Id != tagged.Id && t.Id != other.Id);
        fakes.Titles = fakes.Titles.Select(t => t.Id == tagged.Id || t.Id == recent.Id ? t with { Tags = [1] } : t with { Tags = [] }).ToList();
        SetPlays(fakes, tagged);
        SetPlays(fakes, other, new FakePlay(900_001, other, FakeLibrary.People[1], now.AddDays(-200), 6000, 98, isMovie ? 0 : 1, isMovie ? 0 : 1));
        var (app, client) = await StartAsync(fakes, false, isMovie ? "radarr" : "sonarr", "plex", "tautulli");
        await using var _ = app;
        var filters = FiltersOf(250, new { notTag = new[] { "keep" } });
        await TurnOnAsync(app, client, filters, kind);
        await app.FinishJobsAsync();
        Assert.IsTrue(fakes.Titles.Any(t => t.Id == tagged.Id), "it has the tag");

        // Someone moved the folders to another disk by hand. Plex finds them there, and Radarr or Sonarr still looks in the old place.
        fakes.Titles = fakes.Titles.Select(t => t.Id == tagged.Id || t.Id == other.Id ? t with { IsLostByManager = true, NameInPlex = hasOtherName ? $"Wrong {t.Id}" : null, NumberInPlex = hasOtherName ? 8_000_000 + t.Id : null } : t).ToList();
        SetPlays(fakes, other);
        await SyncAndFinishAsync(app);
        Assert.IsTrue(new[] { tagged, other }.All(title => fakes.Titles.Any(t => t.Id == title.Id)), "it would come back by itself, because Radarr or Sonarr still wants it:\n" + await WhyAsync(app));
        var items = (await app.GetLibraryAsync(client, kind)).Items;
        var lost = items.Where(i => i.Server == "plex").OrderBy(i => i.Tags.Count).ToList();
        CollectionAssert.AreEquivalent(hasOtherName ? new[] { $"Wrong {tagged.Id}", $"Wrong {other.Id}" } : [tagged.Title, other.Title], lost.Select(i => i.Title).ToList());
        Assert.IsTrue(lost.All(i => i.Doubt == Doubt.LostByManager));
        CollectionAssert.AreEqual(new[] { "keep" }, lost[1].Tags.ToList(), "it takes over the tag");
        CollectionAssert.Contains((await PreviewAsync(client, filters, kind)).UncertainIds.ToList(), lost[0].Id);

        fakes.Faults["plex"] = FakeFault.Down;
        await app.SyncAsync();
        Assert.AreEqual(2, await app.QueryAsync(db => db.MediaItems.CountAsync(m => m.Doubt == Doubt.LostByManager)), "Plex said nothing new");
        app.Problems.Clear();
    }

    [TestMethod]
    public async Task An_excluded_series_stays_excluded_when_one_of_its_numbers_is_corrected()
    {
        var (app, client) = await StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 0, series: 25), false, "sonarr", "plex");
        await using var _ = app;
        var title = app.Fakes.Titles.First(t => t.IsManaged && t.TmdbId != 0);
        async Task<LibraryItemDto> ItemAsync() => (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.TvdbId == title.DatabaseId);
        (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { (await ItemAsync()).Id }, ruleId = 0 })).EnsureSuccessStatusCode();
        app.Fakes.Titles = app.Fakes.Titles.Select(t => t.Id == title.Id ? t with { TmdbId = 777_000 } : t).ToList();
        await app.SyncAsync();
        Assert.AreEqual(777_000, (await ItemAsync()).TmdbId);
        CollectionAssert.AreEqual(new[] { 0 }, (await ItemAsync()).KeptFrom.ToArray());
    }

    [TestMethod]
    public async Task A_folder_in_the_library_that_is_a_link_keeps_the_torrent()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        var (app, client) = await StartAsync(fakes, true, "radarr", "sonarr", "plex", "qbittorrent");
        await using var _ = app;
        var torrent = fakes.Torrents.First(t => t.Progress >= 1 && t.Files.Any(f => f is { LibraryPath: not null, IsCopied: false }) && fakes.Titles.Any(m => m.IsMovie && m.IsManaged && m.MovieFile == t.Files[0].LibraryPath));
        var title = fakes.Titles.Single(m => m.IsMovie && m.MovieFile == torrent.Files[0].LibraryPath);
        // The library has no file of its own anymore: its folder points to the one of the torrent.
        var folder = fakes.ToLocal(title.Folder);
        Directory.Delete(folder, true);
        Directory.CreateSymbolicLink(folder, fakes.ToLocal(torrent.ContentPath));
        await app.SyncAsync();
        var record = await app.QueryAsync(db => db.Torrents.AsNoTracking().SingleAsync(t => t.Hash == torrent.Hash));
        Assert.AreEqual(TorrentUse.InUse, record.Use, record.Explanation);
        // By hand it stays as well.
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(record) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.EndsWith(torrent.Name));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status, activity.Summary);
        Assert.IsTrue(File.Exists($"{folder}/{Path.GetFileName(torrent.Files[0].Path)}"));
    }

    [TestMethod]
    public async Task A_part_of_the_library_on_another_disk_behind_a_link_is_not_missing()
    {
        var now = DateTime.UtcNow;
        var fakes = FakeLibrary.Create(now, movies: 40, series: 15);
        var title = fakes.Titles.First(t => t.IsMovie && t.IsManaged && fakes.Torrents.All(torrent => torrent.Files.All(f => f.LibraryPath != t.MovieFile)));
        fakes.Titles = fakes.Titles.Select(t => t.Id == title.Id ? t with { Root = "/media/movies/4k" } : t).ToList();
        var (app, client) = await StartAsync(fakes, true, "radarr", "sonarr", "qbittorrent");
        await using var _ = app;
        Task<List<string>> UnneededAsync() => app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Use == TorrentUse.NoLongerNeeded).OrderBy(t => t.Name).Select(t => t.Name).ToListAsync());
        var before = await UnneededAsync();
        Assert.IsNotEmpty(before);

        var (folder, elsewhere) = ($"{app.MediaDirectory}/library/movies/4k", app.MediaDirectory + "-disk");
        Directory.Move(folder, elsewhere);
        try
        {
            await app.SyncAsync();
            Assert.IsEmpty(await UnneededAsync(), "nobody knows what is used there");
            Directory.CreateSymbolicLink(folder, elsewhere);
            await app.SyncAsync();
            CollectionAssert.AreEqual(before, await UnneededAsync(), "it is there again, behind the link");
        }
        finally
        {
            Directory.Delete(elsewhere, true);
        }
    }

    [TestMethod]
    public async Task What_the_torrent_client_puts_in_a_recycle_bin_gives_no_space_back()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        fakes.MovesToTrash = true;
        var (app, client) = await StartAsync(fakes, true, "radarr", "sonarr", "plex", "qbittorrent");
        await using var _ = app;
        var torrent = await app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Use == TorrentUse.NoLongerNeeded && !t.SharesFiles).FirstAsync());
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(torrent) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.EndsWith(torrent.Name));
        Assert.IsTrue(Directory.EnumerateFiles($"{app.MediaDirectory}/.Trash-1000/files").Any());
        Assert.AreEqual((ActivityStatus.Succeeded, 0L), (activity.Status, activity.BytesFreed));
        StringAssert.Contains(activity.Summary, "moved the files to the recycling bin, so no space was freed yet");
    }

    [TestMethod]
    [DataRow("DELETED/COPY")]
    [DataRow("DELETED/DUPE")]
    [DataRow("DELETED/GOOD")]
    public async Task A_second_attempt_says_nothing_about_the_first_that_the_client_forgot(string status)
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        // NZBGet keeps its history for 30 days. The first one is older than that, and the second attempt isn't.
        fakes.Orphans.Add(("/downloads/completed/movies/Twice.2001.1080p", [new("Twice.2001.1080p.mkv", 9 * Gigabyte)]));
        fakes.Usenet.Add(new FakeUsenetDownload(fakes.Usenet.Count + 1, "Twice.2001.1080p", "movies", 9 * Gigabyte, status, DateTime.UtcNow.AddDays(-10)) { IsByHand = true });
        var (app, _) = await StartAsync(fakes, true, "radarr", "sonarr", "plex", "nzbget", "qbittorrent");
        await using var disposing = app;
        var twice = await app.QueryAsync(db => db.Leftovers.AsNoTracking().SingleAsync(l => l.Name == "Twice.2001.1080p"));
        Assert.AreEqual((LeftoverReason.Unknown, false), (twice.Reason, twice.CanGo), twice.Explanation);
    }

    [TestMethod]
    public async Task A_file_that_changed_while_it_was_compared_stays()
    {
        await using var app = await TestApp.StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 1, series: 0));
        var client = await app.LoginAsync();
        string Make(string name)
        {
            var path = $"{app.MediaDirectory}/{name}";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = File.Create(path)) file.SetLength(24 * Gigabyte);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));
            return path;
        }

        void Link(string name, string original)
        {
            Directory.CreateDirectory(Path.GetDirectoryName($"{app.MediaDirectory}/{name}")!);
            File.CreateHardLink($"{app.MediaDirectory}/{name}", original);
        }

        var original = Make("a/one.mkv");
        Link("a/two.mkv", original);
        Link("a/three.mkv", original);
        Link("library/movie.mkv", Make("downloads/movie.mkv"));
        (await client.PostAsync("/api/duplicates/check", null)).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        var set = await app.QueryAsync(db => db.DuplicateSets.AsNoTracking().SingleAsync());
        (await client.PostAsJsonAsync("/api/duplicates/link", new[] { set.Id })).EnsureSuccessStatusCode();
        await TestApp.WaitUntilAsync(async () => await app.QueryAsync(db => db.ActivitySteps.AnyAsync(s => s.Message.StartsWith("Keeping this file."))), "it is comparing");
        // Radarr puts a better version in the library, under the same name.
        var library = $"{app.MediaDirectory}/library/movie.mkv";
        await File.WriteAllTextAsync($"{app.MediaDirectory}/new.mkv", "a better version");
        File.Move($"{app.MediaDirectory}/new.mkv", library, overwrite: true);
        await app.FinishJobsAsync();
        Assert.AreEqual("a better version", await File.ReadAllTextAsync(library));
        Assert.AreEqual(0, await app.QueryAsync(db => db.Activities.SumAsync(a => a.BytesFreed)));
    }

    [TestMethod]
    public async Task Rules_wait_for_the_media_folder_when_it_is_away()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var title = OldOnes(fakes, now)[0];
        SetPlays(fakes, title);
        var app = await TestApp.StartAsync(fakes, withFiles: true);
        await using var _ = app;
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "plex", "tautulli");
        void AddVideo()
        {
            using var file = File.Create($"{fakes.ToLocal(title.Folder)}/Our own holiday.mkv");
            file.SetLength(2 * Gigabyte);
        }

        AddVideo();
        await app.SyncAsync();
        await TurnOnAsync(app, client, Idle);
        await app.FinishJobsAsync();
        Assert.IsTrue(File.Exists($"{fakes.ToLocal(title.Folder)}/Our own holiday.mkv"), "with the disk it is seen");

        // This app started before the disk was there, so it sees an empty folder. Radarr has the disk.
        var elsewhere = app.MediaDirectory + "-disk";
        Directory.Move(app.MediaDirectory, elsewhere);
        Directory.CreateDirectory(app.MediaDirectory);
        fakes.MediaRoot = elsewhere;
        try
        {
            app.Clock.Advance(TimeSpan.FromDays(2));
            await SyncAndFinishAsync(app);
            Assert.IsTrue(File.Exists($"{fakes.ToLocal(title.Folder)}/Our own holiday.mkv"), await WhyAsync(app));
            Task<string?> ResultAsync() => app.QueryAsync(db => db.TitleRules.Select(r => r.Auto.LastResult).SingleAsync());
            StringAssert.StartsWith(await ResultAsync(), "Skipped. The media folder is missing or empty");
            var folders = await client.GetFromJsonAsync<JsonElement>("/api/folders");
            Assert.AreEqual((false, true), (folders.GetProperty("isThere").GetBoolean(), folders.GetProperty("wasThere").GetBoolean()));

            // Whoever took it away on purpose can say so.
            (await client.DeleteAsync("/api/folders")).EnsureSuccessStatusCode();
            Assert.IsFalse((await client.GetFromJsonAsync<JsonElement>("/api/folders")).GetProperty("wasThere").GetBoolean());
            await SyncAndFinishAsync(app);
            Assert.IsFalse((await ResultAsync())!.StartsWith("Skipped"), await ResultAsync());
            Assert.IsFalse(fakes.Titles.Any(t => t.Id == title.Id), await WhyAsync(app));
        }
        finally
        {
            Directory.Delete(elsewhere, true);
        }
    }

    [TestMethod]
    public async Task A_rule_leaves_a_title_alone_when_its_folder_is_not_seen()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var title = OldOnes(fakes, now)[0];
        SetPlays(fakes, title);
        var (app, client) = await StartAsync(fakes, true, "radarr", "plex", "tautulli");
        await using var _ = app;
        // Radarr has this one on another disk, that this app doesn't have.
        Directory.Delete(fakes.ToLocal(title.Folder), true);
        await app.SyncAsync();
        await TurnOnAsync(app, client, Idle);
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title == $"Remove {title.Title}");
        Assert.AreEqual(ActivityStatus.Failed, activity.Status, activity.Summary);
        StringAssert.Contains(activity.Summary, "(from radarr) in the media folder");
        Assert.IsTrue(fakes.Titles.Any(t => t.Id == title.Id));
        // Someone who chooses it by hand knows what it is.
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.Single(i => i.Title == title.Title);
        (await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item) } })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsFalse(fakes.Titles.Any(t => t.Id == title.Id), await WhyAsync(app));
    }

    // What someone sees before they make it automatic

    [TestMethod]
    [DataRow(true, DisplayName = "only what the owner marked as watched")]
    [DataRow(false, DisplayName = "nothing at all")]
    public async Task Without_real_plays_nothing_is_called_unwatched(bool isMarked)
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        fakes.Plays.Clear();
        if (isMarked) fakes.Marked.AddRange(fakes.Titles.Take(5).Select(t => new FakePlay(0, t, FakeLibrary.People[0], now.AddDays(-600), 0, 100, 0, 0)));
        var (app, client) = await StartAsync(fakes, false, "radarr", "plex");
        await using var _ = app;
        Assert.AreEqual(isMarked, await app.QueryAsync(db => db.MediaPlays.AnyAsync(p => p.IsMarked)));
        StringAssert.Contains((await PreviewAsync(client, Idle)).Problem, "There is no watch history yet");
    }

    [TestMethod]
    public async Task A_server_without_history_does_not_say_that_nobody_watched_its_titles()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var other = FakeLibrary.Create(now, movies: 60, series: 0) is var all ? new FakeLibrary { PlexServerId = new string('e', 40), TautulliSince = now, Titles = all.Titles.Where(t => t.Id > 42 && t.AddedAt < now.AddDays(-200)).ToList() } : null!;
        Assert.IsGreaterThan(3, other.Titles.Count);
        var (app, client) = await StartAsync(fakes, false, "radarr", "plex", "tautulli");
        await using var _ = app;
        Assert.IsGreaterThan(0, (await PreviewAsync(client, Idle)).Ids.Count, "otherwise this says nothing");
        Assert.AreEqual(0, (await app.GetLibraryAsync(client, MediaKind.Movie)).WithoutHistory.Count);
        await app.AddOtherAsync(other, "plex");
        await app.SyncAsync();
        var library = await app.GetLibraryAsync(client, MediaKind.Movie);
        Assert.AreEqual(other.Titles.Count, library.Items.Count(i => i.Server == "plex 2"));
        CollectionAssert.AreEqual(new[] { "plex 2" }, library.WithoutHistory.ToArray());
        var found = (await PreviewAsync(client, Idle)).Ids;
        Assert.IsTrue(library.Items.Where(i => found.Contains(i.Id)).All(i => i.Server == "radarr" && i.LastWatchedAt is not null), "of the others it isn't known whether someone watched them");

        // As soon as something was watched there, its history starts at that moment.
        other.Plays.Add(new FakePlay(1, other.Titles[0], FakeLibrary.People[1], now.AddDays(-190), 6000, 98, 0, 0));
        await app.SyncAsync();
        library = await app.GetLibraryAsync(client, MediaKind.Movie);
        Assert.AreEqual((0, 190), (library.WithoutHistory.Count, (int)Math.Round((now - library.HistoryStartsAt!.Value).TotalDays)));
    }

    [TestMethod]
    public async Task The_same_number_of_other_titles_is_not_what_someone_saw()
    {
        var now = DateTime.UtcNow;
        var (app, client) = await StartAsync(Create(now, movies: 40, series: 0), false, "radarr", "plex", "tautulli");
        await using var _ = app;
        var ids = (await PreviewAsync(client, Idle)).Ids;
        async Task<int> ExcludeAsync(int id) => (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { id }, ruleId = 0 })).IsSuccessStatusCode ? await app.QueryAsync(db => db.KeptTitles.OrderByDescending(k => k.Id).Select(k => k.Id).FirstAsync()) : 0;
        var excluded = await ExcludeAsync(ids[0]);
        var seen = await app.ConfirmAsync(client, MediaKind.Movie, (await PreviewAsync(client, Idle)).Ids);
        Assert.AreEqual(ids.Count - 1, seen.Count);
        await ExcludeAsync(ids[1]);
        (await client.DeleteAsync($"/api/kept/{excluded}")).EnsureSuccessStatusCode();
        Assert.AreEqual(seen.Count, (await PreviewAsync(client, Idle)).Ids.Count);
        var answer = await client.PostAsJsonAsync("/api/title-rules/Movie", new { name = "Old", filters = Idle, mode = "Auto", confirmed = seen });
        Assert.AreEqual(HttpStatusCode.BadRequest, answer.StatusCode);
        StringAssert.Contains(await answer.Content.ReadAsStringAsync(), "The list has changed: 1 title is new or different. Review the updated list and try again.");
        await TurnOnAsync(app, client, Idle);

        // The same when someone chooses one by hand, and it became something else while the question was open.
        var item = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.First(i => i.Id == ids[1]);
        await app.ChangeAsync(db => db.KeptTitles.ExecuteDeleteAsync());
        await app.ChangeAsync(db => db.MediaItems.Where(m => m.Id == item.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.SizeBytes, 5)));
        answer = await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item) } });
        Assert.AreEqual(HttpStatusCode.BadRequest, answer.StatusCode);
        StringAssert.Contains(await answer.Content.ReadAsStringAsync(), $"{item.Title} has changed since the list was loaded.");
    }

    [TestMethod]
    public async Task A_list_from_before_a_change_can_not_be_made_automatic()
    {
        var (app, client) = await StartAsync(FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15), true, "radarr", "sonarr", "plex", "tautulli", "qbittorrent", "nzbget");
        await using var _ = app;
        const string tracker = "tracker.alpha.example";
        (await client.PutAsJsonAsync("/api/torrents/rules", new { tracker, mode = "Manual", minimumDays = 0 })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        async Task<List<string>> LeftoversAsync() => (await app.QueryAsync(db => db.Leftovers.AsNoTracking().Where(l => l.CanGo).ToListAsync())).Select(LeftoverCheck.SeenOf).ToList();
        async Task<List<string>> TorrentsAsync() => (await app.QueryAsync(db => db.Torrents.AsNoTracking().Where(t => t.Tracker == tracker && t.CanGo).ToListAsync())).Select(TorrentJudge.SeenOf).ToList();
        async Task RefusedAsync(string url, object body, string because)
        {
            var answer = await client.PutAsJsonAsync(url, body);
            Assert.AreEqual(HttpStatusCode.BadRequest, answer.StatusCode, url);
            StringAssert.Contains(await answer.Content.ReadAsStringAsync(), because);
        }

        // Everything that decides what is found changes, while nothing can look again yet.
        var radarr = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "radarr").Select(c => c.Id).SingleAsync());
        using (await app.Services.GetRequiredService<WorkLock>().TakeAsync(CancellationToken.None))
        {
            Assert.IsTrue((await client.GetFromJsonAsync<LeftoverEndpoints.LeftoversDto>("/api/leftovers", TestApp.Json))!.IsCurrent);
            (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = true, options = new { minimumDays = 1 } })).EnsureSuccessStatusCode();
            Assert.IsFalse((await client.GetFromJsonAsync<LeftoverEndpoints.LeftoversDto>("/api/leftovers", TestApp.Json))!.IsCurrent);
            await RefusedAsync("/api/features/leftovers", new { enabled = true, mode = "Auto", confirmed = await LeftoversAsync() }, "Settings or services have changed since the last check.");
            Assert.IsTrue((await client.GetFromJsonAsync<TorrentEndpoints.TorrentsDto>("/api/torrents", TestApp.Json))!.IsCurrent, "that is about leftovers");
            (await client.PutAsJsonAsync($"/api/folders/{radarr}", new[] { new { service = "/media/movies", here = $"{app.MediaDirectory}/library/movies" } })).EnsureSuccessStatusCode();
            await RefusedAsync("/api/torrents/rules", new { tracker, mode = "Auto", minimumDays = 0, confirmed = await TorrentsAsync() }, "Settings or services have changed since the last check.");
        }

        await app.FinishJobsAsync();
        await app.SyncAsync();
        (await client.PutAsJsonAsync("/api/features/leftovers", new { enabled = true, mode = "Auto", confirmed = await LeftoversAsync() })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("/api/torrents/rules", new { tracker, mode = "Auto", minimumDays = 0, confirmed = await TorrentsAsync() })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();

        // And for movies: Radarr is another one now, and what the page shows still comes from the one before.
        var before = await PreviewAsync(client, Idle);
        Assert.IsNull(before.Mistake);
        var confirmed = await app.ConfirmAsync(client, MediaKind.Movie, before.Ids);
        await app.ChangeAsync(db => db.ServiceConnections.Where(c => c.Id == radarr).ExecuteUpdateAsync(set => set.SetProperty(c => c.Url, c => c.Url.Replace("127.0.0.1", "localhost"))));
        StringAssert.StartsWith((await PreviewAsync(client, Idle)).Mistake, "Settings or services have changed since the last sync");
        var refused = await client.PostAsJsonAsync("/api/title-rules/Movie", new { name = "Old", filters = Idle, mode = "Auto", confirmed });
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "Settings or services have changed since the last sync");
        Assert.IsNull((await PreviewAsync(client, new { search = "", requester = "any", ranges = new { age = new int?[] { 30, null } }, choices = new { } }, MediaKind.Series)).Mistake, "Radarr says nothing about series");
        await app.SyncAsync();
        await TurnOnAsync(app, client, Idle);
        await app.FinishJobsAsync();
    }

    [TestMethod]
    public async Task A_rule_about_a_server_stays_about_that_server_when_names_change()
    {
        var now = DateTime.UtcNow;
        var fakes = Create(now, movies: 40, series: 0);
        var other = Create(now, movies: 60, series: 0);
        other.Titles = other.Titles.Where(t => t.Id > 40).Select(t => t with { AddedAt = now.AddDays(-500) }).ToList();
        var (app, client) = await StartAsync(fakes, false, "radarr", "plex", "tautulli");
        await using var _ = app;
        await app.AddOtherAsync(other, "radarr");
        await app.SyncAsync();
        // Nothing is that old in this one, and everything in the other one is.
        var filters = new { search = "", requester = "any", ranges = new { age = new int?[] { 100_000, null } }, choices = new { server = new[] { "radarr" } } };
        await TurnOnAsync(app, client, filters);
        async Task RenameAsync(string from, string to)
        {
            var connection = await app.QueryAsync(db => db.ServiceConnections.AsNoTracking().SingleAsync(c => c.Name == from));
            (await client.PutAsJsonAsync($"/api/services/{connection.Id}", new { type = connection.Type, name = to, url = connection.Url, apiKey = FakeServiceEndpoints.Secret })).EnsureSuccessStatusCode();
        }

        Task<TitleRule> RuleAsync() => app.QueryAsync(db => db.TitleRules.AsNoTracking().SingleAsync());
        await RenameAsync("radarr", "Living room");
        StringAssert.Contains((await RuleAsync()).FiltersJson, "\"Living room\"");
        await RenameAsync("radarr 2", "radarr");
        StringAssert.Contains((await RuleAsync()).FiltersJson, "\"Living room\"", "it isn't about the one that has the old name now");
        Assert.IsNull((await RuleAsync()).Auto.PausedBecause);

        // Of a service that is gone, the name stays in the rule. Another one that gets it is not the one it was about.
        var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Name == "Living room").Select(c => c.Id).SingleAsync());
        (await client.DeleteAsync($"/api/services/{id}")).EnsureSuccessStatusCode();
        await app.ChangeAsync(db => db.TitleRules.ExecuteUpdateAsync(set => set.SetProperty(r => r.Auto.PausedBecause, (string?)null)));
        await RenameAsync("radarr", "Living room");
        StringAssert.StartsWith((await RuleAsync()).Auto.PausedBecause, "A new service with the name Living room was added");
        Assert.AreEqual(0, app.Fakes.Changes.Concat(other.Changes).Count(change => change.StartsWith("DELETE")));
    }

    [TestMethod]
    [DataRow(MediaKind.Movie)]
    [DataRow(MediaKind.Series)]
    public async Task Half_a_list_of_titles_takes_nothing_away(MediaKind kind)
    {
        var now = DateTime.UtcNow;
        var name = kind == MediaKind.Movie ? "radarr" : "sonarr";
        var (app, client) = await StartAsync(Create(now, movies: 40, series: 15), false, "radarr", "sonarr", "plex", "tautulli");
        await using var _ = app;
        async Task<List<string>> ReadAsync() => (await app.GetLibraryAsync(client, kind)).Items.OrderBy(i => i.Id).Select(i => $"{i.Id} {i.Title} {i.Server} {string.Join(',', i.Tags)}").ToList();
        var before = await ReadAsync();
        app.Fakes.Faults[name] = FakeFault.Incomplete;
        var activity = await app.SyncAsync();
        Assert.IsTrue(activity.Steps.Any(s => s.Message.Contains("returned an incomplete list")), string.Join("\n", activity.Steps.Select(s => s.Message)));
        CollectionAssert.AreEqual(before, await ReadAsync(), "a title that seems to be gone would lose its tags, and a rule that leaves out a tag would take it");
        StringAssert.Contains((await PreviewAsync(client, kind == MediaKind.Movie ? Idle : new { ranges = new { age = new int?[] { 30, null } } }, kind)).Problem, name);

        // What is really gone does go off the list.
        app.Fakes.Faults.Clear();
        var gone = app.Fakes.Titles.First(t => t.IsMovie == (kind == MediaKind.Movie));
        app.Fakes.Titles = app.Fakes.Titles.Where(t => t != gone).ToList();
        await app.SyncAsync();
        Assert.AreEqual(before.Count - 1, (await ReadAsync()).Count);
    }
}
