using DeveMediaManager.Data;
using DeveMediaManager.Library;

namespace DeveMediaManager.Removal;

/// <summary>Recognizes the same movie or series in every service and after every sync.</summary>
public static class TitleKey
{
    public static string For(MediaItem item) => For(item.TmdbId, item.TvdbId, item.Title, item.Year);

    /// <summary>Home videos and the like have no number in any database, so they go by their name.</summary>
    public static string For(int? tmdbId, int? tvdbId, string title, int? year) =>
        tmdbId is not null ? $"tmdb:{tmdbId}" : tvdbId is not null ? $"tvdb:{tvdbId}" : $"title:{MediaMatcher.Normalize(title)}:{year}";
}

/// <summary>A reason not to remove this one thing, in words the user understands.</summary>
public sealed class RemovalException(string message) : Exception(message);
