using System.Globalization;

namespace DeveMediaManager.Infrastructure;

/// <summary>Numbers and sizes the way they are written in the activity.</summary>
internal static class Text
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Count(long count, string one, string? many = null) => $"{Number(count)} {(count == 1 ? one : many ?? one + "s")}";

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

    public static string Seasons(IEnumerable<int> seasons)
    {
        var numbers = seasons.Order().ToList();
        if (numbers.Count == 1) return numbers[0] == 0 ? "the specials" : $"season {numbers[0]}";
        return $"seasons {string.Join(", ", numbers.SkipLast(1))} and {numbers[^1]}";
    }

    public static string Days(double days) => days % 1 == 0 ? Count((long)days, "day") : $"{days.ToString("0.#", CultureInfo.InvariantCulture)} days";
}
