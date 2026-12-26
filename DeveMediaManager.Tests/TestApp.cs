using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Library;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace DeveMediaManager.Tests;

/// <summary>The real app with its own empty configuration folder, plus fake services on a free port.</summary>
public sealed class TestApp : WebApplicationFactory<LibrarySync>
{
    public const string Password = "demo-password";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _configDirectory = Directory.CreateTempSubdirectory("DeveMediaManager").FullName;
    private WebApplication? _fakeServices;

    public FakeLibrary Fakes { get; private init; } = null!;

    /// <summary>The clock of the app. It only moves when a test moves it.</summary>
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>For looking at a configuration folder from before this version.</summary>
    public string ConfigDirectory => _configDirectory;

    public string FakeUrl => _fakeServices!.Urls.Single();

    public static async Task<TestApp> StartAsync(FakeLibrary? fakes = null)
    {
        var app = new TestApp { Fakes = fakes ?? FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15) };
        app._fakeServices = FakeServiceEndpoints.CreateApp(["--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default", "Warning"], app.Fakes);
        await app._fakeServices.StartAsync();
        return app;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseSetting("ConfigDirectory", _configDirectory)
        .UseSetting("Logging:LogLevel:Default", "Warning")
        .UseSetting("PlexTv:ApiUrl", $"{FakeUrl}/plextv")
        .UseSetting("PlexTv:SignInUrl", $"{FakeUrl}/plextv/auth")
        .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));

    public async Task<HttpClient> LoginAsync()
    {
        var client = CreateClient();
        (await client.PostAsJsonAsync("/api/account/setup", new { username = "demo", password = Password })).EnsureSuccessStatusCode();
        return client;
    }

    public Task<HttpResponseMessage> ConnectAsync(HttpClient client, string type) =>
        client.PostAsJsonAsync("/api/services", new { type, url = $"{FakeUrl}/{type}", apiKey = type == "nzbget" ? null : FakeServiceEndpoints.Secret, username = FakeServiceEndpoints.Secret, password = FakeServiceEndpoints.Secret });

    /// <summary>Runs a sync right away instead of waiting for the background worker.</summary>
    public async Task<Activity> SyncAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<LibrarySync>();
        var id = await Services.GetRequiredService<IActivityRunner>().RunAsync(new(ActivityKind.Sync, "Sync library", "Test", "test"), log => sync.RunAsync(log, CancellationToken.None));
        return await QueryAsync(db => db.Activities.Include(a => a.Steps).SingleAsync(a => a.Id == id));
    }

    public async Task<LibraryDto> GetLibraryAsync(HttpClient client, MediaKind kind) => (await client.GetFromJsonAsync<LibraryDto>($"/api/library/{kind}?timeZone=Etc/UTC", Json))!;

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await query(db);
    }

    public Task<List<string>> ActivityTitlesAsync() => QueryAsync(db => db.Activities.OrderBy(a => a.Id).Select(a => a.Title).ToListAsync());

    /// <summary>Adds a service straight to the database, so the background sync does not start by itself.</summary>
    public async Task AddServicesAsync(params string[] types)
    {
        var secrets = Services.GetRequiredService<Infrastructure.SecretProtector>();
        await using var db = await Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await Infrastructure.SettingsEndpoints.SetSettingAsync(db, LibrarySync.AttemptedAtSetting, Clock.GetUtcNow().UtcDateTime.ToString("O"));
        var secret = secrets.Protect(FakeServiceEndpoints.Secret);
        db.ServiceConnections.AddRange(types.Select(type => new ServiceConnection
        {
            Type = type, Name = type, Url = $"{FakeUrl}/{type}", EncryptedApiKey = type is "qbittorrent" or "nzbget" ? null : secret, Username = FakeServiceEndpoints.Secret, EncryptedPassword = secret
        }));
        await db.SaveChangesAsync();
    }

    /// <summary>Waits for something the background workers do.</summary>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }

        Assert.Fail($"This never happened: {what}");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_fakeServices is not null) await _fakeServices.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_configDirectory, true);
    }
}
