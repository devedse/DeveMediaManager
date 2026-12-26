using System.Globalization;
using System.Text.RegularExpressions;
using DeveMediaManager.Data;
using DeveMediaManager.Services;

namespace DeveMediaManager.Library;

/// <summary>Finds the titles in the library that another service is talking about.</summary>
/// <param name="otherTitles">What a media server calls the items, which can be something else, such as the title in another country.</param>
public sealed partial class MediaMatcher(IReadOnlyCollection<MediaItem> items, IEnumerable<(int ItemId, string Title, int? Year)>? otherTitles = null)
{
    private readonly ILookup<(MediaKind, string), MediaItem> _byDatabaseId =
        items.SelectMany(item => DatabaseIds(item.TmdbId, item.TvdbId, item.ImdbId).Select(id => (Key: (item.Kind, id), item))).ToLookup(p => p.Key, p => p.item);

    private readonly ILookup<(MediaKind, string), (int? Year, MediaItem Item)> _byTitle = Titles(items, otherTitles ?? []).Distinct().ToLookup(title => (title.Item.Kind, title.Name), title => (title.Year, title.Item));

    private readonly ILookup<string, MediaItem> _byFile = items.Where(item => item is { Kind: MediaKind.Movie, FileKey: not null }).ToLookup(item => item.FileKey!);

    private readonly ILookup<string, MediaItem> _byFolder = items.Where(item => item.Kind == MediaKind.Series && MediaNames.LastFolder(item.Path) is not null).ToLookup(item => MediaNames.LastFolder(item.Path)!);

    /// <summary>Every item with one of these ids. There can be more than one, e.g. with a second Radarr for 4K.</summary>
    public IReadOnlyList<MediaItem> FindAll(MediaKind kind, int? tmdbId, int? tvdbId, string? imdbId) =>
        DatabaseIds(tmdbId, tvdbId, imdbId).SelectMany(id => _byDatabaseId[(kind, id)]).Distinct().ToList();

    /// <summary>
    /// The items a title in a media server stands for. The file is the best proof, because it also tells two copies of a
    /// movie apart. Without one of the ids, the title and the year have to do.
    /// </summary>
    public IReadOnlyList<MediaItem> FindAll(MediaKind kind, LibraryEntry entry)
    {
        if (kind == MediaKind.Movie && entry.FileKey is not null && _byFile[entry.FileKey].ToList() is { Count: > 0 } sameFile) return sameFile;
        if (FindAll(kind, entry.TmdbId, entry.TvdbId, entry.ImdbId) is { Count: > 0 } sameId) return sameId;
        return FindByTitle(kind, entry.Title, entry.Year) is { } sameTitle ? [sameTitle] : [];
    }

    /// <summary>The series that has one of these files in its folder.</summary>
    public MediaItem? FindByFolder(IEnumerable<EpisodeFile> episodes) =>
        episodes.SelectMany(episode => episode.Path?.ToLowerInvariant().Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).SkipLast(1) ?? []).Distinct().SelectMany(folder => _byFolder[folder]).FirstOrDefault();

    /// <param name="season">The highest season someone watched, to tell two series with the same name apart.</param>
    public MediaItem? FindByTitle(MediaKind kind, string title, int? year, int? season = null)
    {
        var candidates = FindNamesakes(kind, title, year).ToList();
        if (candidates.Count > 1 && season is not null) candidates = candidates.Where(c => c.Seasons.Any(s => s.SeasonNumber >= season)).ToList();
        // Two different titles with the same name: better no match than the wrong one.
        return candidates.Select(c => (c.TmdbId, c.TvdbId)).Distinct().Count() == 1 ? candidates[0] : null;
    }

    /// <summary>Everything that has this name, also when it isn't clear which one is meant.</summary>
    public IEnumerable<MediaItem> FindNamesakes(MediaKind kind, string title, int? year)
    {
        year ??= YearAtTheEnd().Match(title) is { Success: true } match ? int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture) : null;
        return _byTitle[(kind, Normalize(title))].Where(known => year is null || known.Year is null || Math.Abs(known.Year.Value - year.Value) <= 1).Select(known => known.Item);
    }

    private static IEnumerable<(string Name, int? Year, MediaItem Item)> Titles(IReadOnlyCollection<MediaItem> items, IEnumerable<(int ItemId, string Title, int? Year)> otherTitles)
    {
        var byId = items.ToDictionary(item => item.Id);
        return items.Select(item => (Normalize(item.Title), item.Year, item))
            .Concat(otherTitles.Where(other => byId.ContainsKey(other.ItemId)).Select(other => (Normalize(other.Title), other.Year, byId[other.ItemId])));
    }

    private static IEnumerable<string> DatabaseIds(int? tmdbId, int? tvdbId, string? imdbId)
    {
        if (tmdbId is not null) yield return $"tmdb{tmdbId}";
        if (tvdbId is not null) yield return $"tvdb{tvdbId}";
        if (imdbId is not null) yield return imdbId;
    }

    /// <summary>Makes titles equal that are only written in another way, such as "The Example (2011)" and "Example", or "Part II" and "Part Two".</summary>
    internal static string Normalize(string title)
    {
        var words = Words().Matches(YearAtTheEnd().Replace(title.Replace("&", " and ").Replace("'", "").Replace("’", ""), "").ToLowerInvariant()).Select(word => Numbers.GetValueOrDefault(word.Value, word.Value)).ToList();
        if (words.Count > 1 && words[0] is "the" or "a" or "an") words.RemoveAt(0);
        var text = string.Concat(words);
        return text.Length > 0 ? text : title; // Some titles have no letters or digits at all.
    }

    /// <summary>Without 1 and 10, because "I", "X" and "one" are too often something else.</summary>
    private static readonly Dictionary<string, string> Numbers = new()
    {
        ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["vi"] = "6", ["vii"] = "7", ["viii"] = "8", ["ix"] = "9",
        ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9"
    };

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"\s*\((?<year>(19|20)\d\d)\)\s*$")]
    private static partial Regex YearAtTheEnd();
}
