using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Infrastructure;
using DeveMediaManager.Services;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Features;

/// <summary>
/// Knows whether what a page shows was found with the settings and services of right now. If it wasn't, nobody has seen what
/// would go by itself: the list still tells what the old settings found.
/// </summary>
public sealed class ListState(AppDbContext db, ServiceStore services)
{
    /// <summary>Everything that someone can change and that decides what is found. Ask for it before looking, and store it with <see cref="SetAsync"/> afterwards.</summary>
    public async Task<string> GetInputsAsync(FeatureDefinition feature, CancellationToken ct)
    {
        var options = (await db.GetSettingAsync(feature, ct)).OptionsJson;
        if (feature == FeatureCatalog.Duplicates) return Fingerprint.Of(((DuplicateOptions)FeatureOptionsReader.Read(typeof(DuplicateOptions), options)).MinimumMegabytes);

        var used = (await db.ServiceConnections.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct)).Where(c => IsAbout(c, feature)).Select(c => new { c.Id, c.Type, Server = (c.ServerId ?? c.Url) + string.Concat(c.LeftOutLibraries.Order().Select(id => $" without {id}")) }).ToList();
        if (feature == FeatureCatalog.Movies || feature == FeatureCatalog.Series) return Fingerprint.Of(used);

        var folders = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("Folders:")).OrderBy(s => s.Key).Select(s => new { s.Key, s.Value }).ToListAsync(ct);
        var settings = feature.Options is null ? "" : JsonSerializer.Serialize(FeatureOptionsReader.Read(feature.Options, options), feature.Options);
        var rules = feature != FeatureCatalog.Torrents ? [] : (await db.TrackerRules.AsNoTracking().OrderBy(r => r.Tracker).ToListAsync(ct)).Select(r => new object?[] { r.Tracker, r.MinimumDays, r.MinimumRatio }).ToList();
        return Fingerprint.Of(used, folders, settings, rules);
    }

    /// <summary>Whether what a service says decides what is on a page.</summary>
    public bool IsAbout(ServiceConnection connection, FeatureDefinition feature)
    {
        var integration = services.FindIntegration(connection.Type);
        if (feature == FeatureCatalog.Movies || feature == FeatureCatalog.Series)
            return integration is IMediaServer or IWatchHistorySource or IRequestSource || (integration is ILibrarySource library && FeatureCatalog.For(library.Kind) == feature);
        return integration is IMediaServer or ILibrarySource || (feature == FeatureCatalog.Torrents ? integration is ITorrentSource : integration is IDownloadSource);
    }

    /// <param name="inputs">Null when the list doesn't count anymore, for example because the page was turned off.</param>
    public Task SetAsync(FeatureDefinition feature, string? inputs) => db.SetSettingAsync(KeyOf(feature), inputs ?? "");

    public async Task<bool> IsCurrentAsync(FeatureDefinition feature, CancellationToken ct) =>
        (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyOf(feature), ct))?.Value is { Length: > 0 } inputs && inputs == await GetInputsAsync(feature, ct);

    /// <summary>Why the last check couldn't find out everything, so the page can say so. Null when it could.</summary>
    public async Task<string?> GetProblemAsync(FeatureDefinition feature, CancellationToken ct) => (await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == ProblemOf(feature), ct))?.Value is { Length: > 0 } problem ? problem : null;
    public Task SetProblemAsync(FeatureDefinition feature, string? problem) => db.SetSettingAsync(ProblemOf(feature), problem ?? "");

    private static string ProblemOf(FeatureDefinition feature) => $"CheckProblem:{feature.Key}";
    private static string KeyOf(FeatureDefinition feature) => $"FoundWith:{feature.Key}";
}
