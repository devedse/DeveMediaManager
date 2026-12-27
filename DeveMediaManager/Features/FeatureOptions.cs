using System.Text.Json;
using System.Text.Json.Serialization;
using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Features;

/// <summary>The settings on the page of a feature, next to on or off and Manual or Auto.</summary>
public abstract record FeatureOptions
{
    /// <summary>Why these settings can't be used. Null when they can.</summary>
    public abstract string? FindMistake();
}

/// <param name="PartlyUsedGigabytes">A torrent that is still used for a part may go when that gives back at least this much.</param>
public sealed record TorrentOptions(double PartlyUsedGigabytes = 5) : FeatureOptions
{
    public override string? FindMistake() => PartlyUsedGigabytes is < 0 or > 10_000 ? "The size must be between 0 and 10,000 GB." : null;
}

/// <param name="MinimumDays">Something only counts as left behind when nothing changed in it for this long.</param>
/// <param name="Reasons">What may be removed. The rest is only shown.</param>
public sealed record LeftoverOptions(int MinimumDays = 7, IReadOnlyList<LeftoverReason>? Reasons = null) : FeatureOptions
{
    private static readonly LeftoverReason[] Safe = [LeftoverReason.Suspicious, LeftoverReason.Failed, LeftoverReason.Imported];

    public IReadOnlyList<LeftoverReason> Reasons { get; init; } = Reasons ?? Safe;

    public override string? FindMistake() => MinimumDays is < 1 or > 365 ? "The number of days must be between 1 and 365." : Reasons.Contains(LeftoverReason.Busy) ? "Items that are still in use can't be removed." : null;
}

/// <param name="Hour">When it looks for duplicates, because reading that much is best done at night.</param>
/// <param name="EveryDays">After how many days it looks again.</param>
public sealed record DuplicateOptions(int Hour = 4, int EveryDays = 7, int MinimumMegabytes = 100) : FeatureOptions
{
    public override string? FindMistake() => Hour is < 0 or > 23 ? "Choose an hour between 0 and 23." : EveryDays is < 1 or > 60 ? "The number of days must be between 1 and 60." : MinimumMegabytes is < 1 or > 100_000 ? "The size must be between 1 and 100,000 MB." : null;
}

public static class FeatureOptionsReader
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() }, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static async Task<FeatureSetting> GetSettingAsync(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) =>
        await db.FeatureSettings.AsNoTracking().FirstOrDefaultAsync(f => f.Key == feature.Key, ct) ?? new FeatureSetting { Key = feature.Key, Enabled = feature.EnabledByDefault };

    public static async Task<T> GetOptionsAsync<T>(this AppDbContext db, FeatureDefinition feature, CancellationToken ct) where T : FeatureOptions => (T)Read(typeof(T), (await db.GetSettingAsync(feature, ct)).OptionsJson);

    public static FeatureOptions Read(Type type, string? json) => json is null ? Default(type) : (FeatureOptions)JsonSerializer.Deserialize(json, type, Json)!;

    private static FeatureOptions Default(Type type) => type == typeof(TorrentOptions) ? new TorrentOptions() : type == typeof(LeftoverOptions) ? new LeftoverOptions() : new DuplicateOptions();
}
