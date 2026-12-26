using DeveMediaManager.Data;
using DeveMediaManager.Services;

namespace DeveMediaManager.Library;

/// <summary>Finds the library item that a play or a request is about.</summary>
public sealed class MediaMatcher
{
    private readonly ILookup<(MediaKind, string), MediaItem> _byDatabaseId;
    private readonly ILookup<(MediaKind, string), MediaItem> _byTitle;
    private readonly Dictionary<string, MediaItem> _byRatingKey = [];
    private readonly IReadOnlyList<MediaServerEntry> _serverItems;

    public MediaMatcher(IReadOnlyCollection<MediaItem> items, IReadOnlyList<MediaServerEntry> serverItems)
    {
        _serverItems = serverItems;
        _byDatabaseId = items.SelectMany(item => DatabaseIds(item.TmdbId, item.TvdbId, item.ImdbId).Select(id => (Key: (item.Kind, id), item))).ToLookup(p => p.Key, p => p.item);
        _byTitle = items.ToLookup(item => (item.Kind, Normalize(item.Title)));
        foreach (var entry in serverItems)
        {
            var match = FindAll(entry.Kind, entry.TmdbId, entry.TvdbId, entry.ImdbId).FirstOrDefault() ?? FindByTitle(entry.Kind, entry.Title, entry.Year);
            if (match is not null) _byRatingKey.TryAdd(entry.RatingKey, match);
        }
    }

    /// <summary>Every item with one of these ids. There can be more than one, e.g. with a second Radarr for 4K.</summary>
    public IEnumerable<MediaItem> FindAll(MediaKind kind, int? tmdbId, int? tvdbId, string? imdbId) =>
        DatabaseIds(tmdbId, tvdbId, imdbId).SelectMany(id => _byDatabaseId[(kind, id)]).Distinct();

    /// <summary>The title is the fallback for plays from before the media server gave the item a new id.</summary>
    public int? FindPlayed(MediaKind kind, string? ratingKey, string title, int? year) =>
        (ratingKey is not null && _byRatingKey.TryGetValue(ratingKey, out var item) && item.Kind == kind ? item : FindByTitle(kind, title, year))?.Id;

    /// <summary>The media server knows best since when something is there: Radarr's date changes with every upgrade.</summary>
    public void ApplyAddedDates()
    {
        foreach (var entry in _serverItems.Where(e => e.AddedAt is not null))
        {
            if (_byRatingKey.TryGetValue(entry.RatingKey, out var item)) item.AddedAt = entry.AddedAt;
        }
    }

    private MediaItem? FindByTitle(MediaKind kind, string title, int? year)
    {
        var candidates = _byTitle[(kind, Normalize(title))].Where(item => year is null || item.Year is null || Math.Abs(item.Year.Value - year.Value) <= 1).ToList();
        // Two different titles with the same name: better no match than the wrong one.
        return candidates.Select(c => (c.TmdbId, c.TvdbId)).Distinct().Count() == 1 ? candidates[0] : null;
    }

    private static IEnumerable<string> DatabaseIds(int? tmdbId, int? tvdbId, string? imdbId)
    {
        if (tmdbId is not null) yield return $"tmdb{tmdbId}";
        if (tvdbId is not null) yield return $"tvdb{tvdbId}";
        if (imdbId is not null) yield return imdbId;
    }

    private static string Normalize(string title) => string.Concat(title.ToLowerInvariant().Replace("&", "and").Where(char.IsLetterOrDigit));
}
