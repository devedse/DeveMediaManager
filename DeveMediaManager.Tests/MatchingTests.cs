using DeveMediaManager.Data;
using DeveMediaManager.Library;
using DeveMediaManager.Services;

namespace DeveMediaManager.Tests;

[TestClass]
public class MatchingTests
{
    [TestMethod]
    public void Titles_are_only_matched_when_it_is_certain()
    {
        var matcher = new MediaMatcher(
            [Movie(1, "Silver & Gold", 1994, 10), Movie(2, "Twins", 1988, 20), Movie(3, "Twins", 1988, 21), Movie(4, "Remake", 1960, 30), Movie(5, "Remake", 2020, 31), Movie(6, "The Example 2: Homecoming", 2001, 40)],
            [(1, "Argent et or", 1994)]);

        Assert.AreEqual(1, matcher.FindByTitle(MediaKind.Movie, "Silver and gold!", 1995)?.Id, "a year off");
        Assert.AreEqual(1, matcher.FindByTitle(MediaKind.Movie, "Argent et Or", 1994)?.Id, "the title that the media server uses");
        Assert.AreEqual(5, matcher.FindByTitle(MediaKind.Movie, "Remake", 2020)?.Id, "the year decides");
        Assert.AreEqual(6, matcher.FindByTitle(MediaKind.Movie, "Example II - Homecoming", 2001)?.Id, "written in another way");
        Assert.IsNull(matcher.FindByTitle(MediaKind.Movie, "Twins", 1988), "two candidates");
        Assert.IsNull(matcher.FindByTitle(MediaKind.Movie, "Remake", 1990), "a movie from another year");
        Assert.IsNull(matcher.FindByTitle(MediaKind.Series, "Remake", 2020), "another kind");
    }

    [TestMethod]
    public void Series_with_the_same_name_are_told_apart_by_the_year_or_the_season()
    {
        var old = new MediaItem { Id = 1, Kind = MediaKind.Series, Title = "Paper Harbor", SortTitle = "", Year = 1999, TvdbId = 10, Seasons = [new() { SeasonNumber = 1 }, new() { SeasonNumber = 12 }] };
        var remake = new MediaItem { Id = 2, Kind = MediaKind.Series, Title = "Paper Harbor (2023)", SortTitle = "", Year = 2023, TvdbId = 20, Seasons = [new() { SeasonNumber = 1 }] };
        var matcher = new MediaMatcher([old, remake]);

        Assert.AreEqual(2, matcher.FindByTitle(MediaKind.Series, "Paper Harbor (2023)", null, 1)?.Id, "the year is part of the name");
        Assert.AreEqual(1, matcher.FindByTitle(MediaKind.Series, "Paper Harbor", null, 11)?.Id, "only one has that many seasons");
        Assert.IsNull(matcher.FindByTitle(MediaKind.Series, "Paper Harbor", null, 1), "it can be both");
        Assert.IsNull(matcher.FindByTitle(MediaKind.Series, "Paper Harbor", null, 13), "it can be neither");
    }

    [TestMethod]
    public void The_file_tells_two_copies_apart()
    {
        var hd = Movie(1, "Quiet Harbor", 1999, 10);
        var uhd = Movie(2, "Quiet Harbor", 1999, 10);
        (hd.FileKey, uhd.FileKey) = ("quiet harbor/hd.mkv", "quiet harbor/uhd.mkv");
        var matcher = new MediaMatcher([hd, uhd]);
        var entry = new LibraryEntry(1, "Quiet Harbor", "quiet harbor") { TmdbId = 10, FileKey = "quiet harbor/uhd.mkv" };

        CollectionAssert.AreEqual(new[] { 2 }, matcher.FindAll(MediaKind.Movie, entry).Select(m => m.Id).ToList());
        CollectionAssert.AreEqual(new[] { 1, 2 }, matcher.FindAll(MediaKind.Movie, entry with { FileKey = "other.mkv" }).Select(m => m.Id).ToList(), "without the file, both");
    }

    [TestMethod]
    [DataRow("The Example (2011)", "Example")]
    [DataRow("Example, Part Two", "Example Part II")]
    [DataRow("Rock 'n' Roll", "Rock n Roll")]
    [DataRow("Amélie", "AMÉLIE")]
    public void Different_spellings_are_equal(string one, string other) => Assert.AreEqual(MediaMatcher.Normalize(one), MediaMatcher.Normalize(other));

    [TestMethod]
    [DataRow("The", "the")]
    [DataRow("(500)", "500")]
    [DataRow("1917", "1917")]
    [DataRow("…", "…")]
    public void Short_titles_keep_something(string title, string expected) => Assert.AreEqual(expected, MediaMatcher.Normalize(title));

    [TestMethod]
    public void One_person_has_one_name_everywhere()
    {
        var now = DateTime.UtcNow;
        var tautulli = new PersonReference(0, "Alex", 4001, "alex_plex", now);
        var before = new PersonReference(0, "Old name", 4001, "alex_plex", now.AddDays(-9));
        var plexOwner = new PersonReference(1, "alex_plex", null, "alex_plex", now);
        var seerr = new PersonReference(2, "Alexander", 4001, "alex_plex", now);
        var local = new PersonReference(2, "alex", null, null, now);
        var other = new PersonReference(0, "Alex", 4002, "alex_two", now);
        var names = People.Identify([other, local, seerr, plexOwner, before, tautulli]);

        Assert.AreEqual("Alex", names[tautulli]);
        Assert.AreEqual("Alex", names[before], "a new name also counts for the past");
        Assert.AreEqual("Alex", names[plexOwner], "the owner has no number in the media server, but the account is the same");
        Assert.AreEqual("Alex", names[seerr]);
        Assert.AreNotEqual("Alex", names[other], "somebody else with the same name");
        StringAssert.Contains(names[other], "alex_two");
    }

    [TestMethod]
    [DataRow("4k", 2160)]
    [DataRow("1080", 1080)]
    [DataRow("1920x800", 1080)]
    [DataRow("sd", 480)]
    [DataRow(null, null)]
    public void Resolutions(string? text, int? expected) => Assert.AreEqual(expected, MediaNames.Resolution(text));

    private static MediaItem Movie(int id, string title, int year, int tmdbId) => new() { Id = id, Kind = MediaKind.Movie, Title = title, SortTitle = title, Year = year, TmdbId = tmdbId };
}
