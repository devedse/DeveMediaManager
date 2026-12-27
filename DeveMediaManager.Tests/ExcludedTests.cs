using System.Net.Http.Json;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Removal;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Tests;

/// <summary>What someone excluded has to stay excluded, also when a service calls it something else later on.</summary>
[TestClass]
public class ExcludedTests
{
    private static MediaItem Item(string title, int? tmdb = null, int? tvdb = null, int? year = 2001, int service = 1, int number = 5, MediaKind kind = MediaKind.Movie) =>
        new() { Kind = kind, Title = title, SortTitle = title, Year = year, TmdbId = tmdb, TvdbId = tvdb, ServiceConnectionId = service, ExternalId = number };

    private static bool Finds(MediaItem excluded, MediaItem item) => new ExcludedTitles([ExcludedTitles.Create(excluded, 0, "demo", DateTime.UtcNow)]).Find(item).Count > 0;

    [TestMethod]
    public void It_is_recognized_by_everything_that_is_known()
    {
        Assert.IsTrue(Finds(Item("Quiet Harbor", tmdb: 10), Item("Another name", tmdb: 10, service: 2, number: 9)), "the same number");
        Assert.IsTrue(Finds(Item("Quiet Harbor", tvdb: 20), Item("Another name", tmdb: 10, tvdb: 20, number: 9)), "a number that came later");
        Assert.IsTrue(Finds(Item("Quiet Harbor"), Item("Quiet harbor!", tmdb: 10, service: 2, number: 9)), "the name, when there was no number yet");
        Assert.IsTrue(Finds(Item("Quiet Harbor", tmdb: 10), Item("Quiet Harbor", number: 9)), "and the other way around");
        Assert.IsTrue(Finds(Item("Quiet Harbor"), Item("What it is called now", year: 2002)), "the same thing in the same service");
    }

    [TestMethod]
    public void Another_title_is_not_excluded_by_mistake()
    {
        Assert.IsFalse(Finds(Item("Quiet Harbor", tmdb: 10), Item("Quiet Harbor", tmdb: 11)), "two movies can have the same name and year");
        Assert.IsFalse(Finds(Item("Quiet Harbor", tvdb: 20), Item("Quiet Harbor", tvdb: 21)));
        Assert.IsFalse(Finds(Item("Quiet Harbor", tmdb: 10, tvdb: 20), Item("Something else", tmdb: 11, tvdb: 20)), "the number of a movie counts more than one that is only sometimes there");
        Assert.IsFalse(Finds(Item("Quiet Harbor"), Item("Quiet Harbor", year: 2015, number: 9)), "a remake");
        Assert.IsFalse(Finds(Item("Quiet Harbor", tmdb: 10), Item("Quiet Harbor", tmdb: 10, kind: MediaKind.Series)), "a movie and a series have numbers of their own");
        Assert.IsFalse(Finds(Item("Quiet Harbor", tmdb: 10), Item("Bright Harbor", tmdb: 12)), "the service was started over, and has something else there now");
    }

    [TestMethod]
    public async Task It_stays_excluded_when_its_numbers_change_and_the_service_is_connected_again()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("sonarr");
        await app.SyncAsync();
        var title = app.Fakes.Titles.First(t => t is { IsMovie: false, IsManaged: true, TmdbId: 0 });
        async Task<int> IdAsync() => (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.TvdbId == title.DatabaseId).Id;
        (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { await IdAsync() }, ruleId = 0 })).EnsureSuccessStatusCode();

        async Task CheckAsync(string when)
        {
            var id = await IdAsync();
            var item = (await app.GetLibraryAsync(client, MediaKind.Series)).Items.Single(i => i.Id == id);
            CollectionAssert.AreEqual(new[] { 0 }, item.KeptFrom.ToArray(), when);
            var kept = (await client.GetFromJsonAsync<JsonElement>("/api/kept/Series")).EnumerateArray().Single();
            CollectionAssert.AreEqual(new[] { id }, kept.GetProperty("itemIds").Deserialize<int[]>(), when);
            Assert.AreEqual(System.Net.HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/library/remove", new { items = new[] { TestApp.Chosen(item) } })).StatusCode, when);
        }

        await CheckAsync("before");
        app.Fakes.Titles = app.Fakes.Titles.Select(t => t == title ? t with { TmdbId = 777_000 } : t).ToList();
        await app.SyncAsync();
        await CheckAsync("after Sonarr found out its other number");
        Assert.AreEqual(777_000, await app.QueryAsync(db => db.KeptTitles.Select(k => k.TmdbId).SingleAsync()), "it remembers that number");

        // Everything about the service is forgotten, except for this.
        (await client.DeleteAsync($"/api/services/{await app.QueryAsync(db => db.ServiceConnections.Select(c => c.Id).SingleAsync())}")).EnsureSuccessStatusCode();
        Assert.AreEqual(0, (await client.GetFromJsonAsync<JsonElement>("/api/kept/Series")).EnumerateArray().Single().GetProperty("itemIds").GetArrayLength());
        app.Fakes.Titles = app.Fakes.Titles.Select(t => t.Id == title.Id && !t.IsMovie ? t with { Title = "What it is called now" } : t).ToList();
        await app.AddServicesAsync("sonarr");
        await app.SyncAsync();
        await CheckAsync("after it was connected again");
    }

    [TestMethod]
    [DataRow(MediaKind.Movie)]
    [DataRow(MediaKind.Series)]
    public async Task It_learns_the_numbers_that_it_does_not_know_yet(MediaKind kind)
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr");
        await app.SyncAsync();
        var item = (await app.GetLibraryAsync(client, kind)).Items.First(i => i.TmdbId is not null && (kind == MediaKind.Movie || i.TvdbId is not null));
        (await client.PostAsJsonAsync("/api/kept", new { itemIds = new[] { item.Id }, ruleId = 0 })).EnsureSuccessStatusCode();
        await app.ChangeAsync(async db =>
        {
            var before = await db.KeptTitles.SingleAsync();
            if (kind == MediaKind.Movie) before.TmdbId = null;
            else before.TvdbId = null;
        });
        await app.SyncAsync();
        var kept = await app.QueryAsync(db => db.KeptTitles.AsNoTracking().SingleAsync());
        Assert.AreEqual((item.TmdbId, item.TvdbId), (kept.TmdbId, kept.TvdbId));
    }

    [TestMethod]
    public async Task Two_copies_are_excluded_together()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "radarr");
        await app.SyncAsync();
        var copies = (await app.GetLibraryAsync(client, MediaKind.Movie)).Items.GroupBy(i => i.TmdbId).First(g => g.Count() == 2).Select(i => i.Id).ToList();
        (await client.PostAsJsonAsync("/api/kept", new { itemIds = copies, ruleId = 0 })).EnsureSuccessStatusCode();
        var kept = (await client.GetFromJsonAsync<JsonElement>("/api/kept/Movie")).EnumerateArray().Single();
        CollectionAssert.AreEquivalent(copies, kept.GetProperty("itemIds").Deserialize<int[]>());
    }
}
