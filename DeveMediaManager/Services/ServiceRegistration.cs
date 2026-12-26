using System.Net.Security;
using DeveMediaManager.Services.Import;
using DeveMediaManager.Services.Integrations;
using DeveMediaManager.Services.PlexAccount;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace DeveMediaManager.Services;

public static class ServiceGroups
{
    public const string MediaServer = "Media server";
    public const string Library = "Library managers";
    public const string WatchHistory = "Watch statistics";
    public const string Requests = "Requests";
    public const string Downloads = "Downloads";
}

public static class ServiceRegistration
{
    /// <summary>Every service the app supports, in the order of the Services page. Adding one here is all it takes.</summary>
    public static IServiceCollection AddServiceIntegrations(this IServiceCollection services)
    {
        services.AddTransient<IServiceIntegration, PlexIntegration>();
        services.AddTransient<IServiceIntegration, SeerrIntegration>();
        services.AddTransient<IServiceIntegration, RadarrIntegration>();
        services.AddTransient<IServiceIntegration, SonarrIntegration>();
        services.AddTransient<IServiceIntegration, TautulliIntegration>();
        services.AddTransient<IServiceIntegration, QBittorrentIntegration>();
        services.AddTransient<IServiceIntegration, NzbGetIntegration>();

        services.AddTransient<ServiceHttp>();
        services.AddSingleton<RefusedLogins>();
        AddClient(services, ServiceHttp.Client, acceptAnyCertificate: false);
        AddClient(services, ServiceHttp.ClientForAnyCertificate, acceptAnyCertificate: true);

        services.AddSingleton<PlexSignIns>();
        services.AddTransient<PlexTvClient>();
        services.AddScoped<ServiceStore>();
        services.AddScoped<ServiceChecker>();
        services.AddScoped<ServiceManager>();
        services.AddSingleton<PendingImports>();
        services.AddSingleton<ServiceMonitor>();
        services.AddHostedService(provider => provider.GetRequiredService<ServiceMonitor>());
        return services;
    }

    private static void AddClient(IServiceCollection services, string name, bool acceptAnyCertificate) =>
        services.AddHttpClient(name, client => client.Timeout = TimeSpan.FromMinutes(5))
            .ConfigurePrimaryHttpMessageHandler(() =>
            {
                // The cookies of one service must not end up in the requests to another, so no shared cookie container.
                var handler = new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10), AutomaticDecompression = System.Net.DecompressionMethods.All };
                // Its own exception, because without it every operating system describes this problem in another way.
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, problems) => acceptAnyCertificate || problems == SslPolicyErrors.None ? true : throw new UntrustedCertificateException();
                return handler;
            })
            .AddResilienceHandler("service", pipeline =>
            {
                pipeline.TimeProvider = TimeProvider.System; // Networks don't care about the clock of a test.
                // One retry gets past a hiccup, and still tells quickly that a service is down.
                var retry = new HttpRetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.FromSeconds(1), BackoffType = DelayBackoffType.Constant };
                retry.DisableForUnsafeHttpMethods();
                pipeline.AddRetry(retry).AddTimeout(TimeSpan.FromMinutes(2)); // Big libraries answer slowly.
            });
}
