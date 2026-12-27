using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Downloads;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Services;
using DeveMediaManager.Services.Import;
using DeveMediaManager.Services.PlexAccount;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DeveMediaManager.Tests;

[TestClass]
public class ServiceTests
{
    [TestMethod]
    public async Task An_error_that_repeats_the_key_is_shown_without_it()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        app.Fakes.Faults["tautulli"] = FakeFault.Talkative;
        (await app.ConnectAsync(client, "tautulli")).EnsureSuccessStatusCode();
        foreach (var url in new[] { "/api/services", "/api/activity" })
        {
            var shown = await client.GetStringAsync(url);
            Assert.IsFalse(shown.Contains($"apikey={FakeServiceEndpoints.Secret}", StringComparison.OrdinalIgnoreCase), shown);
            StringAssert.Contains(shown, "apikey=(hidden)");
        }

        var service = new ServiceEndpoint(1, "tautulli", "Tautulli", "http://localhost", "Key+with/more=", "someone", "pass word&");
        Assert.AreEqual("a (hidden) b (hidden) c (hidden) d (hidden) e (hidden)", ServiceHttp.Hide(service, $"a Key+with/more= b key%2bwith%2Fmore%3D c pass word& d pass+word%26 e {Convert.ToBase64String("someone:pass word&"u8)}"));
        Assert.IsNull(ServiceHttp.Hide(service, null));
    }

    [TestMethod]
    public async Task Every_service_connects_and_never_returns_its_credentials()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var definitions = (await client.GetFromJsonAsync<JsonElement>("/api/services")).GetProperty("definitions").EnumerateArray().Select(d => d.GetProperty("key").GetString()!).ToList();
        CollectionAssert.AreEquivalent(new[] { "plex", "radarr", "sonarr", "tautulli", "seerr", "qbittorrent", "nzbget" }, definitions);

        foreach (var type in definitions)
        {
            var saved = await ReadAsync(await app.ConnectAsync(client, type));
            Assert.IsTrue(saved.CheckSucceeded, $"{type}: {saved.CheckMessage}");
        }

        var answer = await client.GetStringAsync("/api/services");
        Assert.IsFalse(answer.Contains(FakeServiceEndpoints.Secret + "\"") && answer.Contains("apiKey\":"), answer);
        var names = JsonDocument.Parse(answer).RootElement.GetProperty("connections")[0].EnumerateObject().Select(p => p.Name).ToList();
        Assert.IsFalse(names.Any(n => n is "apiKey" or "password" || n.StartsWith("encrypted")), string.Join(", ", names));
        var stored = await app.QueryAsync(db => db.ServiceConnections.ToListAsync());
        Assert.IsFalse(stored.Any(c => c.EncryptedApiKey == FakeServiceEndpoints.Secret || c.EncryptedPassword == FakeServiceEndpoints.Secret));
    }

    [TestMethod]
    public async Task There_can_be_more_than_one_of_everything()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await ReadAsync(await app.ConnectAsync(client, "radarr"));

        var twice = await app.ConnectAsync(client, "radarr");
        Assert.AreEqual(HttpStatusCode.BadRequest, twice.StatusCode);
        StringAssert.Contains(await twice.Content.ReadAsStringAsync(), "already connected as Radarr");

        var second = await ReadAsync(await client.PostAsJsonAsync("/api/services", new { type = "radarr", url = "http://127.0.0.1:1", apiKey = "demo" }));
        Assert.AreEqual("Radarr 2", second.Name, "names have to tell them apart");
        Assert.IsFalse(second.CheckSucceeded, "it is saved, although it doesn't answer");
        var renamed = await client.PutAsJsonAsync($"/api/services/{second.Id}", new { type = "radarr", name = "radarr", url = second.Url });
        Assert.AreEqual(HttpStatusCode.BadRequest, renamed.StatusCode);
    }

    [TestMethod]
    [DataRow("sonarr", "/sonarr", "wrong", "rejected the API key")]
    [DataRow("sonarr", "/radarr", "demo", "This is the address of Radarr")]
    [DataRow("sonarr", "", "demo", "This is not the address of")]
    [DataRow("plex", "/plex", "wrong", "rejected the API key")]
    [DataRow("plex", "/sonarr", "demo", "This is not the address of")]
    [DataRow("tautulli", "/tautulli", "wrong", "rejected the API key")]
    [DataRow("seerr", "/seerr", "wrong", "rejected the API key")]
    [DataRow("qbittorrent", "/qbittorrent", "wrong", "rejected the username or password")]
    [DataRow("nzbget", "/nzbget", "wrong", "rejected the username or password")]
    [DataRow("sonarr", "/sonarr", "", "Enter the API key")]
    [DataRow("plex", "/plex", "", "Sign in with Plex")]
    public async Task A_failed_test_says_what_is_wrong(string type, string path, string secret, string expected)
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var isLogin = type is "qbittorrent" or "nzbget";
        var result = await TestAsync(client, new { type, url = app.FakeUrl + path, apiKey = isLogin ? null : secret, username = secret, password = secret });
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, expected);
    }

    [TestMethod]
    [DataRow(429, "is receiving too many requests")]
    [DataRow(503, "is unavailable (503). It may still be starting up.")]
    [DataRow(500, "returned an error (500). Check the logs of")]
    [DataRow(418, "returned an unexpected response (418)")]
    public async Task An_error_of_a_service_is_explained(int status, string expected)
    {
        await using var app = await TestApp.StartAsync();
        StringAssert.Contains((await TestAsync(await app.LoginAsync(), new { type = "sonarr", url = $"{app.FakeUrl}/status/{status}", apiKey = "demo" })).Message, expected);
    }

    [TestMethod]
    public async Task A_key_that_can_not_be_read_anymore_is_asked_for_again()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr");
        await app.SyncAsync();
        var titles = await app.QueryAsync(db => db.MediaItems.CountAsync());
        // As if the folder with the keys of this app was not in the backup.
        await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "radarr").ExecuteUpdateAsync(set => set.SetProperty(c => c.EncryptedApiKey, "bm90IGEga2V5")));
        var sync = await app.SyncAsync();
        Assert.AreEqual(ActivityStatus.Warning, sync.Status);
        Assert.IsTrue(sync.Steps.Any(s => s.Message.Contains("Unable to decrypt the API key of radarr")), string.Join("\n", sync.Steps.Select(s => s.Message)));
        Assert.AreEqual(titles, await app.QueryAsync(db => db.MediaItems.CountAsync()));

        var id = await app.QueryAsync(db => db.ServiceConnections.Where(c => c.Type == "radarr").Select(c => c.Id).SingleAsync());
        var saved = await ReadAsync(await client.PutAsJsonAsync($"/api/services/{id}", new { type = "radarr", name = "radarr", url = $"{app.FakeUrl}/radarr", apiKey = "demo" }));
        Assert.IsTrue(saved.CheckSucceeded, saved.CheckMessage);
    }

    [TestMethod]
    [DataRow("", "Enter the address")]
    [DataRow("ftp://somewhere", "Enter a valid address")]
    [DataRow("http://user:secret@127.0.0.1:1", "can't contain a username or password")]
    [DataRow("http://127.0.0.1:1/?key=5", "can't contain a ? or #")]
    [DataRow("127.0.0.1:1", "connection refused")]
    [DataRow("http://this-does-not-exist.invalid", "unknown host name")]
    public async Task Odd_addresses_are_explained(string url, string expected)
    {
        await using var app = await TestApp.StartAsync();
        StringAssert.Contains((await TestAsync(await app.LoginAsync(), new { type = "sonarr", url, apiKey = "demo" })).Message, expected);
    }

    [TestMethod]
    public async Task A_missing_base_path_is_suggested()
    {
        await using var app = await TestApp.StartAsync();
        app.Fakes.Faults["sonarr"] = FakeFault.Moved;
        var result = await TestAsync(await app.LoginAsync(), new { type = "sonarr", url = $"{app.FakeUrl}/sonarr", apiKey = "demo" });
        Assert.AreEqual((ServiceProblem.Moved, $"{app.FakeUrl}/new/sonarr"), (result.Problem, result.SuggestedUrl));
    }

    [TestMethod]
    public async Task A_self_signed_certificate_can_be_accepted()
    {
        using var key = RSA.Create(2048);
        using var created = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        await using var secure = builder.Build();
        secure.MapGet("/api/v3/system/status", () => new { appName = "Radarr", version = "6.0" });
        await secure.StartAsync();

        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var url = secure.Urls.Single();
        Assert.AreEqual(ServiceProblem.UntrustedCertificate, (await TestAsync(client, new { type = "radarr", url, apiKey = "demo" })).Problem);
        Assert.IsTrue((await TestAsync(client, new { type = "radarr", url, apiKey = "demo", acceptAnyCertificate = true })).Succeeded);
    }

    [TestMethod]
    public async Task Editing_without_a_key_keeps_the_stored_one()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var saved = await ReadAsync(await app.ConnectAsync(client, "radarr"));

        var changed = await ReadAsync(await client.PutAsJsonAsync($"/api/services/{saved.Id}", new { type = "radarr", name = "Movies in 4K", url = saved.Url }));

        Assert.AreEqual("Movies in 4K", changed.Name);
        Assert.IsTrue(changed.CheckSucceeded, changed.CheckMessage);
    }

    [TestMethod]
    public async Task A_service_that_goes_down_is_noticed_and_so_is_its_return()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("radarr");
        await CheckAsync(app);
        app.Fakes.Faults["radarr"] = FakeFault.Down;

        await CheckAsync(app);
        CollectionAssert.DoesNotContain(await app.ActivityTitlesAsync(), "radarr is unavailable", "a restart is not worth a line in the log");
        await CheckAsync(app);
        await CheckAsync(app);
        Assert.AreEqual(1, (await app.ActivityTitlesAsync()).Count(t => t == "radarr is unavailable"));
        Assert.IsNotNull(await app.QueryAsync(db => db.ServiceConnections.Select(c => c.DownSince).SingleAsync()));

        app.Fakes.Faults.Clear();
        await CheckAsync(app);
        CollectionAssert.Contains(await app.ActivityTitlesAsync(), "radarr is available again");
        await TestApp.WaitUntilAsync(() => app.QueryAsync(db => db.MediaItems.AnyAsync()), "a sync when a service is back");
    }

    /// <summary>qBittorrent blocks an address after five failed logins.</summary>
    [TestMethod]
    public async Task A_refused_password_is_not_tried_again_by_itself()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var refused = app.Services.GetRequiredService<RefusedLogins>();
        var saved = await ReadAsync(await client.PostAsJsonAsync("/api/services", new { type = "qbittorrent", url = $"{app.FakeUrl}/qbittorrent", username = "demo", password = "wrong" }));
        Assert.IsFalse(saved.CheckSucceeded);
        var endpoint = new ServiceEndpoint(0, "qbittorrent", "", saved.Url, null, "demo", "wrong");
        Assert.IsNotNull(refused.Find(endpoint));

        // Would the app try the login, it would hear something else now.
        app.Fakes.Faults["qbittorrent"] = FakeFault.Down;
        await CheckAsync(app);
        StringAssert.Contains(await app.QueryAsync(db => db.ServiceConnections.Select(c => c.CheckMessage).SingleAsync()), "rejected the username or password");
        StringAssert.Contains((await client.GetFromJsonAsync<DownloadEndpoints.DownloadsDto>("/api/downloads", TestApp.Json))!.Clients.Single().Problem, "rejected the username or password");

        // The user may try again.
        StringAssert.Contains((await TestAsync(client, new { type = "qbittorrent", url = saved.Url, username = "demo", password = "wrong" })).Message, "is unavailable (503)");
        app.Fakes.Faults.Clear();
        Assert.IsTrue((await ReadAsync(await client.PutAsJsonAsync($"/api/services/{saved.Id}", new { type = "qbittorrent", url = saved.Url, username = "demo", password = "demo" }))).CheckSucceeded);
    }

    [TestMethod]
    public async Task Downloads_come_from_all_clients()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await app.AddServicesAsync("qbittorrent", "nzbget");

        var text = await client.GetStringAsync("/api/downloads");
        Assert.IsFalse(text.Contains("personal-key"), "the address of a tracker has the personal key of the user in it");
        var all = JsonSerializer.Deserialize<DownloadEndpoints.DownloadsDto>(text, TestApp.Json)!;
        Assert.AreEqual(app.Fakes.Torrents.Count + app.Fakes.Usenet.Count + 1, all.Downloads.Count);
        CollectionAssert.AreEquivalent(app.Fakes.Torrents.Select(t => t.Tracker).Distinct().ToList(), all.Downloads.Select(d => d.Source).OfType<string>().Distinct().ToList());

        app.Fakes.Faults["nzbget"] = FakeFault.Down;
        var some = (await client.GetFromJsonAsync<DownloadEndpoints.DownloadsDto>("/api/downloads", TestApp.Json))!;
        Assert.AreEqual(app.Fakes.Torrents.Count, some.Downloads.Count);
        CollectionAssert.AreEqual(new[] { false, true }, some.Clients.Select(c => c.Problem is not null).ToList());
    }

    [TestMethod]
    public async Task Plex_is_connected_by_signing_in()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var signIn = (await (await client.PostAsync("/api/plex/sign-in", null)).Content.ReadFromJsonAsync<PlexEndpoints.SignInDto>())!;
        StringAssert.StartsWith(signIn.Url, $"{app.FakeUrl}/plextv/auth#?clientID=");
        Assert.IsFalse(await IsSignedInAsync());
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync($"/api/plex/sign-in/{signIn.Id}/servers")).StatusCode);

        using var plex = new HttpClient();
        await plex.PostAsync($"{app.FakeUrl}/plextv/approve?code={signIn.Url.Split("&code=")[1].Split('&')[0]}", null);
        Assert.IsTrue(await IsSignedInAsync());

        var servers = (await client.GetFromJsonAsync<List<PlexServer>>($"/api/plex/sign-in/{signIn.Id}/servers", TestApp.Json))!;
        CollectionAssert.AreEqual(new[] { "Demo", "Demo" }, servers.Select(s => s.Name).ToList(), "only servers of this account");
        Assert.IsEmpty(servers[1].Addresses, "an old installation, and another server has its address now");
        Assert.IsNotNull(servers[1].LastSeenAt);
        var server = servers[0]; // The one that answers comes first.
        Assert.AreEqual($"{app.FakeUrl}/plex", server.Addresses.Single().Url, "only addresses that answer");

        var saved = await ReadAsync(await client.PostAsJsonAsync("/api/services", new { type = "plex", url = server.Addresses[0].Url, plexSignIn = signIn.Id, serverId = server.Id }));
        Assert.IsTrue(saved.CheckSucceeded, saved.CheckMessage);
        Assert.IsTrue(saved.FollowsServer);

        // The server gets another address, and the app finds it again.
        await app.QueryAsync(db => db.ServiceConnections.ExecuteUpdateAsync(set => set.SetProperty(c => c.Url, "http://127.0.0.1:1")));
        await CheckAsync(app);
        Assert.AreEqual(server.Addresses[0].Url, await app.QueryAsync(db => db.ServiceConnections.Select(c => c.Url).SingleAsync()));
        CollectionAssert.Contains(await app.ActivityTitlesAsync(), "New address for Plex");

        // The same account can choose another server later, without signing in again.
        var id = await app.QueryAsync(db => db.ServiceConnections.Select(c => c.Id).SingleAsync());
        Assert.AreEqual(2, (await client.GetFromJsonAsync<List<PlexServer>>($"/api/plex/connections/{id}/servers", TestApp.Json))!.Count);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/api/plex/connections/999/servers")).StatusCode);

        // When it goes, Plex forgets that this app was signed in.
        Assert.IsFalse(IsSignedOut());
        (await client.DeleteAsync($"/api/services/{id}")).EnsureSuccessStatusCode();
        Assert.IsTrue(IsSignedOut());

        async Task<bool> IsSignedInAsync() => (await client.GetFromJsonAsync<PlexEndpoints.SignInStatusDto>($"/api/plex/sign-in/{signIn.Id}"))!.SignedIn;
        bool IsSignedOut() => app.Fakes.Changes.Any(change => change.EndsWith("/users/signout"));
    }

    [TestMethod]
    public async Task Signing_in_at_Plex_can_go_wrong()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        using var plex = new HttpClient();

        // Plex is away for a moment, which says nothing about the sign-in.
        var signIn = await StartAsync();
        app.Fakes.Faults["plextv"] = FakeFault.Down;
        Assert.AreEqual(HttpStatusCode.BadGateway, (await client.GetAsync($"/api/plex/sign-in/{signIn.Id}")).StatusCode);
        app.Fakes.Faults.Clear();
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync($"/api/plex/sign-in/{signIn.Id}")).StatusCode);

        // Plex forgets a code that isn't used in time.
        await plex.PostAsync($"{app.FakeUrl}/plextv/expire", null);
        var late = await client.GetAsync($"/api/plex/sign-in/{signIn.Id}");
        Assert.AreEqual(HttpStatusCode.Gone, late.StatusCode);
        StringAssert.Contains(await late.Content.ReadAsStringAsync(), "The Plex sign-in has expired. Sign in again.");

        // Someone who only watches at the server of a friend.
        signIn = await StartAsync();
        await plex.PostAsync($"{app.FakeUrl}/plextv/approve?token=friend&code={signIn.Url.Split("&code=")[1].Split('&')[0]}", null);
        Assert.IsTrue((await client.GetFromJsonAsync<PlexEndpoints.SignInStatusDto>($"/api/plex/sign-in/{signIn.Id}"))!.SignedIn);
        Assert.IsEmpty((await client.GetFromJsonAsync<List<PlexServer>>($"/api/plex/sign-in/{signIn.Id}/servers", TestApp.Json))!);

        async Task<PlexEndpoints.SignInDto> StartAsync() => (await (await client.PostAsync("/api/plex/sign-in", null)).Content.ReadFromJsonAsync<PlexEndpoints.SignInDto>())!;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Settings_come_over_from_Maintainerr(bool byAddress)
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        await ReadAsync(await app.ConnectAsync(client, "tautulli"));

        var response = byAddress
            ? await client.PostAsJsonAsync("/api/import/maintainerr/address", new { url = $"{app.FakeUrl}/maintainerr/" })
            : await client.PostAsync("/api/import/maintainerr/file", new ByteArrayContent(FakeMaintainerr.CreateBackup(app.FakeUrl, FakeServiceEndpoints.Secret)));
        response.EnsureSuccessStatusCode();
        var found = (await response.Content.ReadFromJsonAsync<ImportEndpoints.FoundDto>())!;
        CollectionAssert.AreEqual(new[] { "seerr", "radarr", "radarr", "sonarr", "tautulli", "qbittorrent" }, found.Services.Select(s => s.Type).ToList());
        Assert.AreEqual("Tautulli", found.Services.Single(s => s.Type == "tautulli").ConnectedAs);
        Assert.IsFalse((await response.Content.ReadAsStringAsync()).Contains($"\"{FakeServiceEndpoints.Secret}\""), "the keys stay on the server");

        var results = (await (await client.PostAsJsonAsync($"/api/import/maintainerr/{found.Id}", new { services = new[] { 0, 1, 2, 3, 5 } })).Content.ReadFromJsonAsync<List<ImportEndpoints.ImportedDto>>())!;
        CollectionAssert.AreEqual(new[] { true, true, false, true, true }, results.Select(r => r.Succeeded).ToList());
        CollectionAssert.AreEquivalent(new[] { "Tautulli", "Seerr", "Radarr", "Radarr 4K", "Sonarr", "qBittorrent" }, await app.QueryAsync(db => db.ServiceConnections.Select(c => c.Name).ToListAsync()));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/import/maintainerr/{found.Id}", new { services = new[] { 0 } })).StatusCode, "once");
        await TestApp.WaitUntilAsync(() => app.QueryAsync(db => db.Activities.AnyAsync(a => a.Reason == "Services were imported from Maintainerr" && a.Status == ActivityStatus.Warning)), "one sync, with a warning about the Radarr that doesn't answer");
    }

    [TestMethod]
    public async Task Another_file_is_not_an_import()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        var database = await File.ReadAllBytesAsync(typeof(ServiceTests).Assembly.Location);
        StringAssert.Contains(await SendAsync(database), "is not a database");
        "SQLite format 3\0"u8.CopyTo(database);
        StringAssert.Contains(await SendAsync(database), "database");

        async Task<string> SendAsync(byte[] file)
        {
            var response = await client.PostAsync("/api/import/maintainerr/file", new ByteArrayContent(file));
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }
    }

    /// <summary>Checks all services, a few minutes after the last time.</summary>
    private static Task CheckAsync(TestApp app)
    {
        app.Clock.Advance(TimeSpan.FromMinutes(2));
        return app.Services.GetRequiredService<ServiceMonitor>().CheckAsync(CancellationToken.None);
    }

    private static async Task<ServiceEndpoints.TestDto> TestAsync(HttpClient client, object input) =>
        (await (await client.PostAsJsonAsync("/api/services/test", input)).Content.ReadFromJsonAsync<ServiceEndpoints.TestDto>(TestApp.Json))!;

    private static async Task<ServiceEndpoints.ConnectionDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.IsTrue(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ServiceEndpoints.ConnectionDto>(TestApp.Json))!;
    }
}
