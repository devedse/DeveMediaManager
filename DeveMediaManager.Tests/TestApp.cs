using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Torrents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace DeveMediaManager.Tests;

/// <summary>The real app with its own empty configuration folder, plus fake services on a free port.</summary>
public sealed class TestApp : WebApplicationFactory<LibrarySync>
{
    public const string Password = "demo-password";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _configDirectory = Directory.CreateTempSubdirectory("DeveMediaManager").FullName;
    private readonly string _mediaDirectory = Directory.CreateTempSubdirectory("DeveMediaManagerMedia").FullName;
    private readonly ProblemLogger _logger;
    private readonly List<WebApplication> _others = [];
    private WebApplication? _fakeServices;

    private TestApp() => _logger = new ProblemLogger(Problems);

    public FakeLibrary Fakes { get; private init; } = null!;

    /// <summary>What the app itself reported as a problem. A test that expects one empties it, any other fails on it.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Problems { get; } = [];

    /// <summary>The clock of the app. It only moves when a test moves it.</summary>
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>For looking at a configuration folder from before this version.</summary>
    public string ConfigDirectory => _configDirectory;

    /// <summary>The folder with the library and the downloads. Empty unless the app was started with files.</summary>
    public string MediaDirectory => _mediaDirectory;

    public string FakeUrl => _fakeServices!.Urls.Single();

    /// <param name="withFiles">Also makes the files of the titles and the downloads, as if the media folder is mounted.</param>
    public static async Task<TestApp> StartAsync(FakeLibrary? fakes = null, bool withFiles = false)
    {
        var app = new TestApp { Fakes = fakes ?? FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15) };
        if (withFiles) app.Fakes.CreateFiles(app._mediaDirectory);
        app._fakeServices = await StartServicesAsync(app.Fakes);
        return app;
    }

    private static async Task<WebApplication> StartServicesAsync(FakeLibrary library)
    {
        var services = FakeServiceEndpoints.CreateApp(["--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Default", "Warning"], library);
        await services.StartAsync();
        return services;
    }

    /// <summary>Connects a second server of the same kind, with a library of its own.</summary>
    public async Task AddOtherAsync(FakeLibrary library, string type)
    {
        library.MediaRoot = Fakes.MediaRoot;
        _others.Add(await StartServicesAsync(library));
        await AddServicesAsync([type], _others[^1].Urls.Single(), " 2");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseSetting("ConfigDirectory", _configDirectory)
        .UseSetting("MediaDirectory", _mediaDirectory)
        .UseSetting("webroot", Directory.CreateDirectory(Path.Combine(_configDirectory, "web")).FullName) // The app says so when the pages are not there.
        .UseSetting("Logging:LogLevel:Default", "Warning")
        .UseSetting("PlexTv:ApiUrl", $"{FakeUrl}/plextv")
        .UseSetting("PlexTv:SignInUrl", $"{FakeUrl}/plextv/auth")
        .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock).AddSingleton<ILoggerProvider>(_logger));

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
        using var one = await Services.GetRequiredService<WorkLock>().TakeAsync(CancellationToken.None);
        await using var scope = Services.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<LibrarySync>();
        var id = await Services.GetRequiredService<IActivityRunner>().RunAsync(new(ActivityKind.Sync, "Sync library", "Test", "test"), async log =>
        {
            await sync.RunAsync(log, CancellationToken.None);
            await SyncWorker.CheckAsync(Services.GetRequiredService<IServiceScopeFactory>(), log, CancellationToken.None);
        });
        return await QueryAsync(db => db.Activities.Include(a => a.Steps).SingleAsync(a => a.Id == id));
    }

    /// <summary>Waits until everything is done that was started, and returns what happened in the meantime.</summary>
    public async Task<List<Activity>> FinishJobsAsync(long after = 0)
    {
        await WaitUntilAsync(async () => !await QueryAsync(db => db.Jobs.AnyAsync()), "all jobs are done");
        return await QueryAsync(db => db.Activities.Include(a => a.Steps).Where(a => a.Id > after && a.Kind != ActivityKind.Settings && a.Kind != ActivityKind.Services && a.Kind != ActivityKind.Account).OrderBy(a => a.Id).ToListAsync());
    }

    public Task<long> LastActivityAsync() => QueryAsync(async db => await db.Activities.MaxAsync(a => (long?)a.Id) ?? 0);

    public async Task ChangeAsync(Func<AppDbContext, Task> change)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await change(db);
        await db.SaveChangesAsync();
    }

    public async Task<LibraryDto> GetLibraryAsync(HttpClient client, MediaKind kind) => (await client.GetFromJsonAsync<LibraryDto>($"/api/library/{kind}?timeZone=Etc/UTC", Json))!;

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var db = await Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await query(db);
    }

    public Task<List<string>> ActivityTitlesAsync() => QueryAsync(db => db.Activities.OrderBy(a => a.Id).Select(a => a.Title).ToListAsync());

    /// <summary>What a page sends of something that was chosen on it. Whoever chose it saw it like this.</summary>
    public static object Chosen(TorrentRecord record) => new { clientId = record.ServiceConnectionId, hash = record.Hash, seen = TorrentJudge.SeenOf(record) };
    public static object Chosen(Leftover leftover) => new { path = leftover.Path, seen = LeftoverCheck.SeenOf(leftover) };
    public static object Chosen(LibraryItemDto item, params int[] seasons) => new { id = item.Id, seasons = seasons.Length == 0 ? null : seasons, seen = item.Seen };

    /// <summary>A job for a title as it is known right now.</summary>
    public Task AddJobAsync(int itemId, int? ruleId, string title = "Remove it") => ChangeAsync(async db =>
    {
        var item = await db.MediaItems.AsNoTracking().SingleAsync(m => m.Id == itemId);
        db.Jobs.Add(JobQueue.Create(JobKind.RemoveTitle, new TitleRemover.Payload(item.Id, TitleKey.SeenOf(item), item.Kind, item.Title, null, ruleId), title, "Test", "Schedule", ruleId is { } id ? TitleRules.GroupOf(id) : "test"));
    });

    /// <summary>What a page sends along to make a rule automatic: everything that was in the list.</summary>
    public async Task<List<string>> ConfirmAsync(HttpClient client, MediaKind kind, IEnumerable<int> ids) => (await GetLibraryAsync(client, kind)).Items.Where(item => ids.Contains(item.Id)).Select(item => item.Seen).ToList();

    /// <summary>Adds a service straight to the database, so the background sync does not start by itself.</summary>
    public Task AddServicesAsync(params string[] types) => AddServicesAsync(types, FakeUrl, "");

    private async Task AddServicesAsync(string[] types, string url, string ending)
    {
        var secrets = Services.GetRequiredService<Infrastructure.SecretProtector>();
        await using var db = await Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        await Infrastructure.SettingsEndpoints.SetSettingAsync(db, LibrarySync.AttemptedAtSetting, Clock.GetUtcNow().UtcDateTime.ToString("O"));
        var secret = secrets.Protect(FakeServiceEndpoints.Secret);
        db.ServiceConnections.AddRange(types.Select(type => new ServiceConnection
        {
            Type = type, Name = type + ending, Url = $"{url}/{type}", EncryptedApiKey = type is "qbittorrent" or "nzbget" ? null : secret, Username = FakeServiceEndpoints.Secret, EncryptedPassword = secret
        }));
        await db.SaveChangesAsync();
    }

    /// <summary>Waits for something the background workers do.</summary>
    public static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        // Normally this takes less than a second. A computer that is busy with other things gets its time.
        for (var start = Environment.TickCount64; Environment.TickCount64 - start < 180_000; await Task.Delay(50))
            if (await condition()) return;

        Assert.Fail($"This never happened: {what}");
    }

    public override async ValueTask DisposeAsync()
    {
        _logger.IsStopping = true;
        await base.DisposeAsync();
        foreach (var services in _others.Append(_fakeServices).OfType<WebApplication>()) await services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_configDirectory, true);
        Directory.Delete(_mediaDirectory, true);
        if (!Problems.IsEmpty) Assert.Fail($"The app reported something that the test didn't expect:\n{string.Join('\n', Problems)}");
    }
}
