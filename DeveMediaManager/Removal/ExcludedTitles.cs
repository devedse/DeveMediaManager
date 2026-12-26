using DeveMediaManager.Data;
using DeveMediaManager.Library;

namespace DeveMediaManager.Removal;

/// <summary>
/// Finds what excludes a title. A service can find out a number of a title later on, or be connected again, and what someone
/// excluded has to stay excluded then. So it looks at everything that is known about both of them.
/// </summary>
public sealed class ExcludedTitles
{
    private readonly ILookup<(MediaKind, int?), KeptTitle> _byTmdb;
    private readonly ILookup<(MediaKind, int?), KeptTitle> _byTvdb;
    private readonly ILookup<(MediaKind, string), KeptTitle> _byName;
    private readonly ILookup<(MediaKind, int?, int?), KeptTitle> _byPlace;

    public ExcludedTitles(IEnumerable<KeptTitle> all)
    {
        var kept = all.ToList();
        _byTmdb = kept.Where(k => k.TmdbId is not null).ToLookup(k => (k.Kind, k.TmdbId));
        _byTvdb = kept.Where(k => k.TvdbId is not null).ToLookup(k => (k.Kind, k.TvdbId));
        _byName = kept.ToLookup(k => (k.Kind, NameOf(k.Title, k.Year)));
        _byPlace = kept.Where(k => k.ExternalId is not null).ToLookup(k => (k.Kind, k.ServiceConnectionId, k.ExternalId));
    }

    public IReadOnlyList<KeptTitle> Find(MediaItem item) =>
        // Sonarr knows a series by its number in TVDB, and the one in TMDB is only an extra that can be corrected later on.
        _byTmdb[(item.Kind, item.TmdbId)].Concat(_byTvdb[(item.Kind, item.TvdbId)].Where(kept => item.Kind == MediaKind.Series || !IsOther(kept.TmdbId, item.TmdbId)))
            // Without a number that both have, the name decides, or else that it is the same thing in the same service.
            .Concat(_byName[(item.Kind, NameOf(item.Title, item.Year))].Concat(_byPlace[(item.Kind, item.ServiceConnectionId, item.ExternalId)]).Where(kept => !IsOther(kept.TmdbId, item.TmdbId) && !IsOther(kept.TvdbId, item.TvdbId)))
            .Distinct().ToList();

    /// <summary>Remembers the numbers that were found out since.</summary>
    public static void Learn(KeptTitle kept, MediaItem item) => (kept.TmdbId, kept.TvdbId) = (kept.TmdbId ?? item.TmdbId, kept.TvdbId ?? item.TvdbId);

    public static KeptTitle Create(MediaItem item, int ruleId, string keptBy, DateTime at) => new()
    {
        Kind = item.Kind, Key = TitleKey.For(item), Title = item.Title, Year = item.Year, TmdbId = item.TmdbId, TvdbId = item.TvdbId, ServiceConnectionId = item.ServiceConnectionId, ExternalId = item.ExternalId,
        RuleId = ruleId, KeptBy = keptBy, KeptAt = at
    };

    private static bool IsOther(int? one, int? other) => one is not null && other is not null && one != other;

    private static string NameOf(string title, int? year) => $"{MediaMatcher.Normalize(title)}:{year}";
}
