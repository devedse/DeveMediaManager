using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DeveMediaManager.Accounts;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.Features;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Library;
using DeveMediaManager.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var configDirectory = Path.GetFullPath(builder.Configuration["ConfigDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "config"));
try
{
    Directory.CreateDirectory(Path.Combine(configDirectory, "keys"));
}
catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
{
    Console.Error.WriteLine($"Can't write to the configuration folder {configDirectory}: {ex.Message}");
    Console.Error.WriteLine("Create the folder you mounted there yourself, and make sure the user in your compose file owns it.");
    return 1;
}

builder.Services.AddDbContextFactory<AppDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(configDirectory, "devemediamanager.db")}"));
builder.Services.AddDataProtection().SetApplicationName("DeveMediaManager").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(configDirectory, "keys")));
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IActivityRunner, ActivityRunner>();
builder.Services.AddServiceIntegrations();
builder.Services.AddScoped<LibrarySync>();
builder.Services.AddScoped<LibraryQuery>();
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
    await db.Activities.Where(a => a.Status == ActivityStatus.Running).ExecuteUpdateAsync(set => set
        .SetProperty(a => a.Status, ActivityStatus.Interrupted)
        .SetProperty(a => a.Summary, "The app stopped before this was finished."));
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
api.MapActivityEndpoints();
api.MapFeatureEndpoints();
api.MapPreferenceEndpoints();
api.MapSettingsEndpoints();
api.MapLibraryEndpoints();
api.MapGet("/version", () => new { Version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] });
api.Map("/{**path}", () => Results.NotFound());

app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache" });

await app.RunAsync();
return 0;
