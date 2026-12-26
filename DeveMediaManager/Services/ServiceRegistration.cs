using DeveMediaManager.Services.Integrations;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace DeveMediaManager.Services;

public static class ServiceGroups
{
    public const string MediaServer = "Media server";
    public const string Library = "Library";
    public const string WatchHistory = "Watch history";
    public const string Requests = "Requests";
    public const string Downloads = "Downloads";
}

public static class ServiceRegistration
{
    /// <summary>Every service the app supports, in the order of the Services page. Adding one here is all it takes.</summary>
    public static IServiceCollection AddServiceIntegrations(this IServiceCollection services)
    {
        // The cookies of one service must not end up in the requests to another, so no shared cookie container.
        services.AddHttpClient<ServiceHttp>(client => client.Timeout = TimeSpan.FromMinutes(3))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
            .AddResilienceHandler("service", pipeline =>
            {
                // One retry gets past a hiccup, and still tells quickly that a service is down.
                var retry = new HttpRetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.FromSeconds(1), BackoffType = DelayBackoffType.Constant };
                retry.DisableForUnsafeHttpMethods();
                pipeline.AddRetry(retry).AddTimeout(TimeSpan.FromSeconds(60)); // Big libraries answer slowly.
            });

        services.AddTransient<IServiceIntegration, PlexIntegration>();
        services.AddTransient<IServiceIntegration, RadarrIntegration>();
        services.AddTransient<IServiceIntegration, SonarrIntegration>();
        services.AddTransient<IServiceIntegration, TautulliIntegration>();
        services.AddTransient<IServiceIntegration, SeerrIntegration>();
        services.AddTransient<IServiceIntegration, QBittorrentIntegration>();
        services.AddTransient<IServiceIntegration, NzbGetIntegration>();

        services.AddScoped<ServiceStore>();
        return services;
    }
}
