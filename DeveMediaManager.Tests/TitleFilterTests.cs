using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Library;
using DeveMediaManager.Removal;

namespace DeveMediaManager.Tests;

/// <summary>A rule has to find the same titles as the page shows. The page has the same tests, with the same examples.</summary>
[TestClass]
public class TitleFilterTests
{
    private static readonly JsonElement Examples = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "filter-examples.json")));
    private static readonly DateTime Now = Examples.GetProperty("now").GetDateTime().ToUniversalTime();

    private static T? Get<T>(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.Deserialize<T>() : default;

    private static LibraryItemDto Read(JsonElement item, int id)
    {
        var watched = Get<Dictionary<string, int>>(item, "watched") ?? [];
        return new LibraryItemDto(id, Get<string>(item, "title")!, "", Get<int?>(item, "year"), (long)(Get<double>(item, "gigabytes") * (1L << 30)), Get<int?>(item, "added") is { } days ? Now.AddDays(-days) : null,
            Get<string>(item, "quality"), Get<string>(item, "status"), null, Get<string>(item, "server")!, Get<string>(item, "library"), Get<bool?>(item, "monitored"), Get<List<string>>(item, "genres") ?? [], Get<List<string>>(item, "tags") ?? [],
            Get<List<string>>(item, "languages") ?? [], Get<double?>(item, "rating"), Get<int?>(item, "runtime"), Get<string>(item, "certification"), Get<string>(item, "studio"), Get<int?>(item, "resolution"), Get<string>(item, "codec"),
            null, null, null, null, 0, 0, watched.Count == 0 ? null : Now.AddDays(-watched.Values.Min()), watched.Count, [], [],
            watched.Select(w => new WatcherDto(w.Key, 1, 0, 100, false, Now.AddDays(-w.Value), [])).ToList(), (Get<List<string>>(item, "requestedBy") ?? []).Select(user => new RequestDto(user, Now.AddDays(-500), [])).ToList())
        {
            LastAddedAt = Get<int?>(item, "added") is { } added ? Now.AddDays(-added) : null,
            Doubt = Get<string>(item, "doubt") is { } doubt ? Enum.Parse<Doubt>(doubt) : null
        };
    }

    private static readonly List<LibraryItemDto> Items = Examples.GetProperty("items").EnumerateArray().Select(Read).ToList();

    /// <summary>For a series the newest of both counts, and nothing when that of the episodes isn't known.</summary>
    private static readonly List<LibraryItemDto> Series = Examples.GetProperty("seriesItems").EnumerateArray()
        .Select((item, id) => Read(item, id) with { LastAddedAt = Get<int?>(item, "newest") is { } newest ? Now.AddDays(-Math.Min(newest, Get<int>(item, "added"))) : null }).ToList();

    public static IEnumerable<object[]> Names => new[] { (MediaKind.Movie, "examples"), (MediaKind.Series, "seriesExamples") }
        .SelectMany(list => Examples.GetProperty(list.Item2).EnumerateArray().Select(example => new object[] { list.Item1, example.GetProperty("name").GetString()! }));

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void The_server_finds_what_the_page_shows(MediaKind kind, string name)
    {
        var example = Examples.GetProperty(kind == MediaKind.Movie ? "examples" : "seriesExamples").EnumerateArray().Single(e => e.GetProperty("name").GetString() == name);
        var filter = TitleFilter.Parse(example.GetProperty("filters"), kind);
        var found = (kind == MediaKind.Movie ? Items : Series).Where(item => filter.Matches(item, Now, TimeZoneInfo.Utc)).ToList();
        CollectionAssert.AreEqual(example.GetProperty("finds").Deserialize<List<string>>(), found.Select(item => item.Title).ToList());
        if (example.TryGetProperty("uncertain", out var uncertain))
            CollectionAssert.AreEqual(uncertain.Deserialize<List<string>>(), found.Where(item => filter.IsUncertain(item, Examples.GetProperty("historyStartsAt").GetDateTime().ToUniversalTime(), Now)).Select(item => item.Title).ToList());
    }

    /// <summary>Without the watch history or the requests, a rule with one of these can't be trusted.</summary>
    [TestMethod]
    [DataRow("""{"ranges":{"idle":[30,null]}}""", true, false)]
    [DataRow("""{"ranges":{"watchers":[null,0]}}""", true, false)]
    [DataRow("""{"choices":{"watchedBy":["Kim"]}}""", true, false)]
    [DataRow("""{"choices":{"notWatchedBy":["Kim"]}}""", true, false)]
    [DataRow("""{"choices":{"requestedBy":["Kim"]}}""", false, true)]
    [DataRow("""{"requester":"watched"}""", true, true)]
    [DataRow("""{"ranges":{"size":[10,null],"age":[30,null]},"choices":{"genre":["Drama"]}}""", false, false)]
    public void It_says_what_it_needs_to_know(string json, bool usesPlays, bool usesRequests)
    {
        var filter = TitleFilter.Parse(json, MediaKind.Movie);
        Assert.AreEqual((usesPlays, usesRequests), (filter.UsesPlays, filter.UsesRequests));
    }

    [TestMethod]
    public void A_day_starts_at_midnight_where_the_user_lives()
    {
        var filter = TitleFilter.Parse("""{"ranges":{"idle":[1,null]}}""", MediaKind.Movie);
        var late = Items[0] with { LastWatchedAt = new DateTime(2026, 6, 16, 22, 30, 0, DateTimeKind.Utc) };
        var morning = new DateTime(2026, 6, 17, 8, 0, 0);
        Assert.IsTrue(filter.Matches(late, morning, TimeZoneInfo.Utc), "that was yesterday evening");
        Assert.IsFalse(filter.Matches(late, morning, TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam")), "there it was half past twelve at night, so today");
    }

    [TestMethod]
    public void Episodes_are_only_for_series()
    {
        const string json = """{"ranges":{"episodes":[2,null]}}""";
        var filter = TitleFilter.Parse(json, MediaKind.Series);
        Assert.IsTrue(filter.Matches(Items[0] with { EpisodeFileCount = 2 }, Now, TimeZoneInfo.Utc));
        Assert.IsFalse(filter.Matches(Items[0] with { EpisodeFileCount = 1 }, Now, TimeZoneInfo.Utc));
        Assert.ThrowsExactly<FormatException>(() => TitleFilter.Parse(json, MediaKind.Movie));
    }

    [TestMethod]
    [DataRow("5")]
    [DataRow("[]")]
    [DataRow("not json")]
    [DataRow("""{"size":[1,2]}""")]
    [DataRow("""{"requester":"someone"}""")]
    [DataRow("""{"ranges":{"size":[1]}}""")]
    [DataRow("""{"ranges":{"size":["a",null]}}""")]
    [DataRow("""{"ranges":[1]}""")]
    [DataRow("""{"choices":{"genre":[1]}}""")]
    [DataRow("""{"search":5}""")]
    public void What_it_does_not_understand_is_never_left_out(string json) => Assert.ThrowsExactly<FormatException>(() => TitleFilter.Parse(json, MediaKind.Movie));
}
