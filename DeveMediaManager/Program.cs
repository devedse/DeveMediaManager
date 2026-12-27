using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Disk;
using DeveMediaManager.Downloads;
using DeveMediaManager.Duplicates;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Jobs;
using DeveMediaManager.Leftovers;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;
using DeveMediaManager.Services;
using DeveMediaManager.Services.Import;
using DeveMediaManager.Services.PlexAccount;
using DeveMediaManager.Torrents;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Scalar.AspNetCore;

// The app is in English, so numbers in the activity are too, whatever the language of the server is.
CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var configDirectory = Path.GetFullPath(builder.Configuration["ConfigDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "config"));
// The keys that the stored API keys are encrypted with. Keep them somewhere else, and a copy of the configuration folder alone is of no use to anyone.
var keysDirectory = Path.GetFullPath(builder.Configuration["KeysDirectory"] ?? Path.Combine(configDirectory, "keys"));
try
{
    Directory.CreateDirectory(configDirectory);
    Directory.CreateDirectory(keysDirectory);
    if (!OperatingSystem.IsWindows()) MakePrivate(keysDirectory);
}
catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
{
    Console.Error.WriteLine($"Unable to write to the configuration folder {configDirectory}: {ex.Message}");
    Console.Error.WriteLine("Make sure that the folder you mounted there exists and is writable by the user in your compose file.");
    return 1;
}

builder.Services.AddDbContextFactory<AppDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(configDirectory, "devemediamanager.db")}")
    // Whoever uses the transaction gets the error itself. This one also comes when a sync is cut off, and that is no error.
    .ConfigureWarnings(warnings => warnings.Log((RelationalEventId.TransactionError, LogLevel.Debug))));
builder.Services.AddDataProtection().SetApplicationName("DeveMediaManager").PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IActivityRunner, ActivityRunner>();
builder.Services.AddSingleton<LoginLog>();
builder.Services.AddServiceIntegrations();
builder.Services.AddScoped<LibrarySync>();
builder.Services.AddScoped<LibraryQuery>();
builder.Services.AddScoped<PosterStore>();
builder.Services.AddSingleton<MediaDisk>();
builder.Services.AddSingleton<FileRemover>();
builder.Services.AddScoped<FolderSettings>();
builder.Services.AddScoped<LibraryFolders>();
builder.Services.AddScoped<ServerLibraries>();
builder.Services.AddScoped<ImportHistory>();
builder.Services.AddScoped<ListState>();
builder.Services.AddScoped<TitleRules>();
builder.Services.AddScoped<AutoPauser>();
builder.Services.AddScoped<TitleRemover>();
builder.Services.AddSingleton<TorrentFileCache>();
builder.Services.AddScoped<TorrentReader>();
builder.Services.AddScoped<TorrentCheck>();
builder.Services.AddScoped<TorrentRemover>();
builder.Services.AddScoped<LeftoverCheck>();
builder.Services.AddScoped<LeftoverRemover>();
builder.Services.AddScoped<DuplicateFinder>();
builder.Services.AddScoped<DuplicateLinker>();
builder.Services.AddSingleton<WorkLock>();
builder.Services.AddSingleton<JobQueue>();
builder.Services.AddHostedService<JobWorker>();
builder.Services.AddSingleton<SyncWorker>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<SyncWorker>());

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "DeveMediaManager";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromDays(30);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = AccountEndpoints.ValidateSessionAsync;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(AccountEndpoints.LoginRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddProblemDetails();
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();

var app = builder.Build();

await using (var db = await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
{
    await db.Database.MigrateAsync();
    if (args.FirstOrDefault() == PasswordReset.Command) return await PasswordReset.RunAsync(app.Services, args.ElementAtOrDefault(1), Console.Out);
    await db.Activities.Where(a => a.Status == ActivityStatus.Running).ExecuteUpdateAsync(set => set
        .SetProperty(a => a.Status, ActivityStatus.Interrupted)
        .SetProperty(a => a.Summary, "DeveMediaManager was stopped before this was finished."));
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Files in /assets have a hash in their name. The others keep their name, so the browser has to check for a new version.
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl =
        context.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache"
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.MapDefaultEndpoints();

var api = app.MapGroup("/api").RequireAuthorization();
api.MapAccountEndpoints();
api.MapServiceEndpoints();
api.MapPlexEndpoints();
api.MapImportEndpoints();
api.MapActivityEndpoints();
api.MapFeatureEndpoints();
api.MapPreferenceEndpoints();
api.MapSettingsEndpoints();
api.MapLibraryEndpoints();
api.MapRemovalEndpoints();
api.MapDownloadEndpoints();
api.MapTorrentEndpoints();
api.MapLeftoverEndpoints();
api.MapDuplicateEndpoints();
api.MapFolderEndpoints();
api.MapSpaceEndpoints();
api.MapJobEndpoints();
api.MapGet("/version", () => new { Version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] });
api.Map("/{**path}", () => Results.NotFound());

app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache" });

await app.RunAsync();
return 0;

[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
static void MakePrivate(string directory)
{
    try
    {
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
    {
        // Not every kind of volume supports this. The app works without it.
    }
}
