using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeveMediaManager.Data;
using DeveMediaManager.Library;

namespace DeveMediaManager.Removal;

/// <summary>
/// The filters of the Movies and Series pages. The page itself works them out in the browser (filters.ts), and a rule that
/// removes by itself has to find exactly the same titles. The tests of both read the same examples: filter-examples.json.
/// </summary>
public sealed class TitleFilter
{
    private const string Nobody = "(nobody)";
    private const string None = "(none)";
    private const double Gigabyte = 1L << 30;

    /// <summary>A watch history that goes back this far says enough about what nobody ever watched.</summary>
    private const double EnoughHistoryDays = 365;

    private sealed record Slider(string Name, Func<LibraryItemDto, Day, double?> Value, MediaKind? Kind = null);
    private sealed record Choice(string Name, Func<LibraryItemDto, IEnumerable<string>> Values, bool IsExclusion = false);

    private static readonly Dictionary<string, Slider> Sliders = new()
    {
        ["size"] = new("Size", (i, _) => i.SizeBytes / Gigabyte),
        ["idle"] = new("Last watched", (i, day) => i.LastWatchedAt is { } last ? day.Today - day.Of(last) : double.PositiveInfinity),
        // Of a series the newest episode counts, because a new season of an old series is new.
        ["age"] = new("Added", (i, day) => i.LastAddedAt is { } added ? Math.Max(0, day.Today - day.Of(added)) : null),
        ["watchers"] = new("People who watched", (i, _) => i.Watchers.Count),
        ["rating"] = new("Rating", (i, _) => i.Rating),
        ["year"] = new("Year", (i, _) => i.Year),
        ["runtime"] = new("Runtime", (i, _) => i.RuntimeMinutes, MediaKind.Movie),
        ["episodes"] = new("Episodes on disk", (i, _) => i.EpisodeFileCount, MediaKind.Series)
    };

    private static readonly Dictionary<string, Choice> Choices = new()
    {
        ["requestedBy"] = new("Requested by", i => i.Requests.Count > 0 ? i.Requests.Select(r => r.User) : [Nobody]),
        ["watchedBy"] = new("Watched by", i => i.Watchers.Select(w => w.User)),
        ["notWatchedBy"] = new("Not watched by", i => i.Watchers.Select(w => w.User), IsExclusion: true),
        ["genre"] = new("Genre", i => i.Genres),
        ["tag"] = new("Tag", i => i.Tags.Count > 0 ? i.Tags : [None]),
        ["notTag"] = new("Without the tag", i => i.Tags, IsExclusion: true),
        ["resolution"] = new("Resolution", i => i.Resolution is > 0 and var lines ? [lines.ToString(CultureInfo.InvariantCulture)] : []),
        ["quality"] = new("Quality", i => One(i.Quality)),
        ["codec"] = new("Video codec", i => One(i.VideoCodec)),
        ["language"] = new("Language", i => i.Languages),
        ["certification"] = new("Age rating", i => One(i.Certification)),
        ["studio"] = new("Studio or network", i => One(i.Studio)),
        ["status"] = new("Status", i => One(i.Status)),
        ["monitored"] = new("Monitored", i => i.Monitored is { } monitored ? [monitored ? "yes" : "no"] : []),
        ["library"] = new("Library", i => [string.IsNullOrEmpty(i.Library) ? None : i.Library]),
        ["server"] = new("Service", i => [i.Server])
    };

    private readonly MediaKind _kind;
    private readonly string[] _words;
    private readonly string _requester;
    private readonly Dictionary<string, (double? From, double? To)> _ranges = [];
    private readonly Dictionary<string, HashSet<string>> _choices = [];

    private TitleFilter(MediaKind kind, string search, string requester) => (_kind, _words, _requester) = (kind, Normalize(search).Split(' ', StringSplitOptions.RemoveEmptyEntries), requester);

    private static IEnumerable<string> One(string? value) => string.IsNullOrEmpty(value) ? [] : [value];

    /// <summary>For how many days nobody may have watched it. Null when that isn't asked.</summary>
    public double? IdleDays => _ranges.TryGetValue("idle", out var range) ? range.From : null;

    /// <summary>For how many days it must be here already.</summary>
    public double? AgeDays => _ranges.TryGetValue("age", out var range) ? range.From : null;

    /// <summary>What the page calls that filter.</summary>
    public string AgeName => _kind == MediaKind.Movie ? "Added" : "Newest episode";

    public bool IsEmpty => _words.Length == 0 && _requester == "any" && _ranges.Count == 0 && _choices.Count == 0;
    public bool UsesPlays => _requester != "any" || _ranges.ContainsKey("idle") || _ranges.ContainsKey("watchers") || _choices.ContainsKey("watchedBy") || _choices.ContainsKey("notWatchedBy");
    public bool UsesRequests => _requester != "any" || _choices.ContainsKey("requestedBy");

    /// <summary>
    /// Reads the filters of the page. Something it doesn't know is an error, and not left out: without it the filters would
    /// find more titles than the page shows.
    /// </summary>
    /// <exception cref="FormatException">With a message for the user.</exception>
    public static TitleFilter Parse(JsonElement json, MediaKind kind)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new FormatException("There are no filters.");
        foreach (var part in json.EnumerateObject()) if (part.Name is not ("search" or "requester" or "ranges" or "choices")) throw Unknown(part.Name);

        var requester = Get(json, "requester")?.GetString() ?? "any";
        if (requester is not ("any" or "watched" or "not-watched")) throw Unknown(requester);
        var filter = new TitleFilter(kind, Get(json, "search")?.GetString() ?? "", requester);
        foreach (var range in Get(json, "ranges")?.EnumerateObject().ToList() ?? [])
        {
            if (!Sliders.TryGetValue(range.Name, out var slider) || (slider.Kind is not null && slider.Kind != kind)) throw Unknown(range.Name);
            if (range.Value.ValueKind != JsonValueKind.Array || range.Value.GetArrayLength() != 2) throw Unknown(range.Name);
            var (from, to) = (ReadEnd(range.Value[0], range.Name), ReadEnd(range.Value[1], range.Name));
            if (from is not null || to is not null) filter._ranges[range.Name] = (from, to);
        }

        foreach (var choice in Get(json, "choices")?.EnumerateObject().ToList() ?? [])
        {
            if (!Choices.ContainsKey(choice.Name) || choice.Value.ValueKind != JsonValueKind.Array) throw Unknown(choice.Name);
            var chosen = choice.Value.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Unknown(choice.Name)).ToHashSet();
            if (chosen.Count > 0) filter._choices[choice.Name] = chosen;
        }

        return filter;
    }

    public static TitleFilter Parse(string json, MediaKind kind)
    {
        try
        {
            return Parse(JsonSerializer.Deserialize<JsonElement>(json), kind);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("These filters can't be read.", ex);
        }
    }

    /// <param name="now">In the time zone of the user, because that decides which day it is.</param>
    public bool Matches(LibraryItemDto item, DateTime now, TimeZoneInfo zone)
    {
        var text = Normalize($"{item.Title} {item.Year}");
        if (!_words.All(text.Contains)) return false;
        foreach (var (key, chosen) in _choices)
            if (Choices[key].Values(item).Any(chosen.Contains) == Choices[key].IsExclusion) return false;

        if (_requester != "any")
        {
            var watchers = item.Watchers.Select(w => w.User).ToHashSet();
            if (item.Requests.Count == 0 || item.Requests.Any(r => watchers.Contains(r.User)) != (_requester == "watched")) return false;
        }

        var day = new Day(now, zone);
        return _ranges.All(range => Sliders[range.Key].Value(item, day) is { } value && !(value < range.Value.From) && !(value > range.Value.To));
    }

    /// <summary>
    /// Whether nobody knows if someone watched it, because it was here before the watch history starts or for another reason,
    /// see <see cref="Doubt"/>. An automatic rule leaves it alone then. The page shows which ones these are, see filters.ts.
    /// </summary>
    public bool IsUncertain(LibraryItemDto item, DateTime? historyStartsAt, DateTime utcNow) =>
        item.Doubt == Doubt.LostByManager || (UsesPlays && (item.Doubt is not null || IsOlderThanHistory(item, historyStartsAt, utcNow)));

    private bool IsOlderThanHistory(LibraryItemDto item, DateTime? historyStartsAt, DateTime utcNow) =>
        item.LastWatchedAt is null && historyStartsAt is { } start && start > utcNow.AddDays(-(IdleDays ?? EnoughHistoryDays)) && (item.AddedAt is null || item.AddedAt < start);

    /// <summary>
    /// A person or tag that must keep titles out of the list, but that nothing has anymore. Someone may have another name
    /// now, and then the filter no longer protects anything.
    /// </summary>
    public string? FindMissingExclusion(IReadOnlyCollection<LibraryItemDto> all)
    {
        foreach (var (key, chosen) in _choices.Where(choice => Choices[choice.Key].IsExclusion))
        {
            var known = all.SelectMany(Choices[key].Values).ToHashSet();
            if (chosen.FirstOrDefault(value => !known.Contains(value)) is { } missing) return $"The filter \"{Choices[key].Name}\" has \"{missing}\", but nothing in your library has that anymore.";
        }

        return null;
    }

    /// <summary>Whether it only finds titles of some services, and this is one of them.</summary>
    public bool IsAbout(string service) => _choices.TryGetValue("server", out var chosen) && chosen.Contains(service);

    /// <summary>The same filters after a service got another name. They go by that name, because that is what the page shows.</summary>
    public static string Rename(string filters, string from, string to)
    {
        var json = JsonNode.Parse(filters)!;
        if (json["choices"]?["server"] is not JsonArray chosen) return filters;
        json["choices"]!["server"] = new JsonArray([.. chosen.Select(name => (string?)name == from ? to : (string?)name).Distinct().Select(name => JsonValue.Create(name))]);
        return json.ToJsonString();
    }

    private static JsonElement? Get(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static double? ReadEnd(JsonElement end, string name) => end.ValueKind switch { JsonValueKind.Null => null, JsonValueKind.Number => end.GetDouble(), _ => throw Unknown(name) };

    private static FormatException Unknown(string name) => new($"The filter \"{name}\" isn't known.");

    /// <summary>Without accents and capitals, so "amelie" finds "Amélie".</summary>
    private static string Normalize(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormD).Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();

    /// <summary>Counts days the way people do: something from yesterday evening is a day old this morning.</summary>
    private readonly struct Day(DateTime now, TimeZoneInfo zone)
    {
        public double Today { get; } = DateOnly.FromDateTime(now).DayNumber;

        public double Of(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone)).DayNumber;
    }
}
