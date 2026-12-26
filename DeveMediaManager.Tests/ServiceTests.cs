using System.Net.Http.Json;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Services;
using DeveMediaManager.Services.Integrations;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Tests;

[TestClass]
public class ServiceTests
{
    [TestMethod]
    public async Task Every_service_connects_and_never_returns_its_credentials()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var definitions = (await client.GetFromJsonAsync<JsonElement>("/api/services")).GetProperty("definitions").EnumerateArray().Select(d => d.GetProperty("key").GetString()!).ToList();
        CollectionAssert.AreEquivalent(new[] { "plex", "radarr", "sonarr", "tautulli", "seerr", "qbittorrent", "nzbget" }, definitions);

        foreach (var type in definitions)
        {
            var saved = await (await app.ConnectAsync(client, type)).Content.ReadFromJsonAsync<ServiceEndpoints.ConnectionDto>();
            Assert.IsTrue(saved!.CheckSucceeded, $"{type}: {saved.CheckMessage}");
        }

        var names = (await client.GetFromJsonAsync<JsonElement>("/api/services")).GetProperty("connections")[0].EnumerateObject().Select(p => p.Name).ToList();
        Assert.IsFalse(names.Any(n => n is "apiKey" or "password" || n.StartsWith("encrypted")), string.Join(", ", names));
        var stored = await app.QueryAsync(db => db.ServiceConnections.ToListAsync());
        Assert.IsFalse(stored.Any(c => c.EncryptedApiKey == FakeServiceEndpoints.Secret || c.EncryptedPassword == FakeServiceEndpoints.Secret));
    }

    [TestMethod]
    [DataRow("sonarr", "/sonarr", "wrong", "did not accept")]
    [DataRow("sonarr", "/radarr", "demo", "This is the address of Radarr")]
    [DataRow("sonarr", "", "demo", "it isn't")]
    [DataRow("tautulli", "/tautulli", "wrong", "Invalid apikey")]
    [DataRow("qbittorrent", "/qbittorrent", "wrong", "did not accept")]
    [DataRow("nzbget", "/nzbget", "wrong", "did not accept")]
    [DataRow("sonarr", "/sonarr", "", "Enter the API key")]
    public async Task A_failed_test_says_what_is_wrong(string type, string path, string secret, string expected)
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var response = await client.PostAsJsonAsync("/api/services/test", new { type, url = app.FakeUrl + path, apiKey = secret, username = secret, password = secret });
        var result = await response.Content.ReadFromJsonAsync<ServiceEndpoints.TestResult>();
        Assert.IsFalse(result!.Succeeded);
        StringAssert.Contains(result.Message, expected);
    }

    [TestMethod]
    public async Task An_address_where_nothing_listens_is_recognized()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var response = await client.PostAsJsonAsync("/api/services/test", new { type = "sonarr", url = "http://127.0.0.1:1", apiKey = "demo" });
        StringAssert.Contains((await response.Content.ReadFromJsonAsync<ServiceEndpoints.TestResult>())!.Message, "nothing is listening");
    }

    [TestMethod]
    public async Task Editing_without_a_key_keeps_the_stored_one()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var saved = await (await app.ConnectAsync(client, "radarr")).Content.ReadFromJsonAsync<ServiceEndpoints.ConnectionDto>();

        var response = await client.PutAsJsonAsync($"/api/services/{saved!.Id}", new { type = "radarr", name = "Movies in 4K", url = saved.Url });
        var changed = await response.Content.ReadFromJsonAsync<ServiceEndpoints.ConnectionDto>();

        Assert.AreEqual("Movies in 4K", changed!.Name);
        Assert.IsTrue(changed.CheckSucceeded, changed.CheckMessage);
    }

    [TestMethod]
    public void Tautulli_rows_with_empty_values_are_understood()
    {
        PlayEntry? Parse(string json) => TautulliIntegration.Parse(JsonDocument.Parse(json).RootElement);

        var movie = Parse("""{"row_id":7,"media_type":"movie","rating_key":123,"title":"Quiet Harbor","year":1999,"friendly_name":"Alex","user":"alex_plex","stopped":1750000000,"play_duration":60,"percent_complete":40,"watched_status":0.5,"grandparent_rating_key":"","media_index":""}""");
        Assert.AreEqual((7L, MediaKind.Movie, "123", "Quiet Harbor", 1999, "Alex", "alex_plex", false),
            (movie!.ExternalId, movie.Kind, movie.RatingKey, movie.Title, movie.Year, movie.UserName, movie.AccountName, movie.Completed));
        Assert.IsNull(movie.SeasonNumber);

        var episode = Parse("""{"row_id":8,"media_type":"episode","rating_key":9,"grandparent_rating_key":5,"grandparent_title":"Paper Tide","title":"Pilot","year":2020,"parent_media_index":"2","media_index":3,"friendly_name":"Kim","stopped":1750000000,"percent_complete":97,"watched_status":1}""");
        Assert.AreEqual(("5", "Paper Tide", 2, 3, "Pilot", true), (episode!.RatingKey, episode.Title, episode.SeasonNumber, episode.EpisodeNumber, episode.EpisodeTitle, episode.Completed));
        Assert.IsNull(episode.Year, "the year of an episode is not the year of its series");

        Assert.IsNull(Parse("""{"row_id":null,"media_type":"movie","title":"Playing right now","stopped":1750000000}"""));
        Assert.IsNull(Parse("""{"row_id":9,"media_type":"track","title":"Music","stopped":1750000000}"""));
    }
}
