using System.Globalization;

namespace DeveMediaManager.Infrastructure;

/// <summary>Numbers and sizes the way they are written in the activity.</summary>
internal static class Text
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Count(long count, string one, string? many = null) => $"{Number(count)} {(count == 1 ? one : many ?? one + "s")}";

    /// <summary>Why Auto was paused: more goes at once than someone agreed to.</summary>
    public static string TooMany(string what, int most) => $"{what} can be removed at once, which is more than usual (at most {Number(most)}). Review the list before turning Auto back on.";

    /// <summary>The end of the summary of a check.</summary>
    public static string CanBeRemoved(int count, long freesBytes) => count == 0 ? "Nothing can be removed." : $"{Number(count)} can be removed, which frees up {Size(freesBytes)}.";

    public static string Size(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 999.5 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit < 3 || value >= 99.95 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    /// <summary>For example "Plex, Radarr and Sonarr".</summary>
    public static string Join(IEnumerable<string> names) => names.ToList() is [.. { Count: > 0 } first, var last] ? $"{string.Join(", ", first)} and {last}" : string.Concat(names);

    public static string Seasons(IEnumerable<int> seasons)
    {
        var numbers = seasons.Order().ToList();
        if (numbers.Count == 1) return numbers[0] == 0 ? "the specials" : $"season {numbers[0]}";
        return $"seasons {string.Join(", ", numbers.SkipLast(1))} and {numbers[^1]}";
    }

    public static string Days(double days) => days % 1 == 0 ? Count((long)days, "day") : $"{days.ToString("0.#", CultureInfo.InvariantCulture)} days";
}
