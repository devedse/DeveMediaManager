using System.Text.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Services;
using DeveMediaManager.Services.Integrations;

namespace DeveMediaManager.Tests;

/// <summary>
/// Reads answers that were recorded from the real applications: Radarr 7.1, Sonarr 4.0, Plex 1.43, Tautulli 2.19,
/// Seerr 3.5, qBittorrent 5.3 and NZBGet 26.3. They were shortened and the titles were replaced.
/// </summary>
[TestClass]
public class RecordedAnswerTests
{
    private static readonly Dictionary<int, string> Tags = Read("radarr-tag").EnumerateArray().ToDictionary(t => t.GetProperty("id").GetInt32(), t => t.GetProperty("label").GetString()!);

    [TestMethod]
    public void Radarr()
    {
        var movies = Read("radarr-movie").EnumerateArray().Select(m => RadarrIntegration.Parse(m, Tags)).ToList();

        var movie = movies.Single(m => m.Title == "Quiet Harbor");
        Assert.AreEqual((1968, 10331, 36856152L, "WEBDL-1080p", 1080, "H.264", 7.8, 96, "NR", "Northlight"),
            (movie.Year!.Value, movie.TmdbId!.Value, movie.SizeBytes, movie.Quality, movie.Resolution!.Value, movie.VideoCodec, movie.Rating!.Value, movie.RuntimeMinutes!.Value, movie.Certification, movie.Studio));
        CollectionAssert.AreEqual(new[] { "keep" }, movie.Tags.ToList());
        CollectionAssert.AreEqual(new[] { "English" }, movie.Languages.ToList());
        CollectionAssert.Contains(movie.Genres.ToList(), "Horror");
        Assert.IsTrue(movie.Monitored);
        Assert.IsNotNull(movie.PosterVersion);
        StringAssert.StartsWith(movie.PosterVersion, "h=");
        Assert.AreEqual(2160, movies.Single(m => m.Title == "Paper Orchard").Resolution);

        var wanted = movies.Single(m => m.Title == "Hollow Summit");
        Assert.AreEqual((0L, null, null), (wanted.SizeBytes, wanted.Quality, wanted.Resolution), "without a file the details of the file are missing");
    }

    [TestMethod]
    public void Sonarr()
    {
        var series = Read("sonarr-series").EnumerateArray().Select(s => SonarrIntegration.Parse(s, Tags)).ToList();
        var parade = series.Single(s => s.Title == "The Winter Parade");
        Assert.AreEqual((71471, 106774015L, "ended", 7.3, "Channel Nine"), (parade.TvdbId!.Value, parade.SizeBytes, parade.Status, parade.Rating!.Value, parade.Studio));
        StringAssert.StartsWith(parade.PosterVersion, "lastWrite=");
        var season = parade.Seasons.Single(s => s.SeasonNumber == 1);
        Assert.AreEqual((4, 36), (season.EpisodeFileCount, season.EpisodeCount));

        var episodes = SonarrIntegration.ParseEpisodes([.. Read("sonarr-episode").EnumerateArray()], [.. Read("sonarr-episodefile").EnumerateArray()]);
        CollectionAssert.AreEquivalent(new[] { (1, 1), (1, 2), (1, 3), (1, 4), (2, 1), (2, 2) }, episodes.Select(e => (e.SeasonNumber, e.EpisodeNumber)).ToList());
        Assert.AreEqual(parade.SizeBytes, episodes.Sum(e => e.SizeBytes), "a file with two episodes counts once");
        Assert.AreEqual(season.EpisodeFileCount, episodes.Count(e => e.SeasonNumber == 1));
    }

    [TestMethod]
    public void Plex_library()
    {
        var movies = Plex("plex-movies").Select(m => PlexIntegration.Parse(m, MediaKind.Movie, "server", "Films")).ToList();
        var movie = movies.Single(m => m.Details.Title == "Quiet Harbor");
        Assert.AreEqual(("2", 10331, 36856152L, 1080, "H.264", "Films"), (movie.RatingKey, movie.Details.TmdbId!.Value, movie.Details.SizeBytes, movie.Details.Resolution!.Value, movie.Details.VideoCodec, movie.Details.Library));
        Assert.AreEqual(2160, movies.Single(m => m.Details.Title == "Paper Orchard").Details.Resolution);

        // The same file has another folder in every application, but its own name and folder are the same.
        var inRadarr = Read("radarr-movie").EnumerateArray().Select(m => RadarrIntegration.Parse(m, Tags)).Single(m => m.Title == "Quiet Harbor");
        Assert.AreEqual(inRadarr.FileKey, movie.Details.FileKey);

        var show = Plex("plex-shows").Select(s => PlexIntegration.Parse(s, MediaKind.Series, "server", "Shows")).Single(s => s.Details.Title == "The Winter Parade");
        Assert.AreEqual((71471, 0L, 25), (show.Details.TvdbId!.Value, show.Details.SizeBytes, show.Details.RuntimeMinutes!.Value));

        var episodes = Plex("plex-episodes").Select(PlexIntegration.ParseEpisode).ToList();
        Assert.HasCount(6, episodes);
        Assert.AreEqual(5, episodes.Select(e => e.Path).Distinct().Count(), "two episodes are in one file");
    }

    [TestMethod]
    public void Plex_history()
    {
        var names = Plex("plex-accounts", "Account").Where(a => a.GetProperty("name").GetString() != "").ToDictionary(a => a.GetProperty("id").GetInt64(), a => a.GetProperty("name").GetString()!);
        var plays = Plex("plex-history").Select(row => PlexIntegration.ParsePlay(row, names)).ToList();
        CollectionAssert.AllItemsAreNotNull(plays);
        Assert.IsTrue(plays.All(p => p!.Completed));

        var episode = plays.First(p => p!.Title == "The Winter Parade" && p.RatingKey is not null)!;
        Assert.AreEqual(("11", MediaKind.Series), (episode.RatingKey, episode.Kind));
        Assert.IsNotNull(episode.SeasonNumber);

        var gone = plays.Single(p => p!.Title == "The Velvet Tide")!;
        Assert.IsNull(gone.RatingKey, "of something that is gone, only the title is left");
        Assert.AreEqual(1926, gone.Year);
        Assert.IsTrue(plays.Any(p => p!.UserName == "Former user 555999"), "an account that was removed from the server");
        Assert.IsTrue(plays.Where(p => p!.AccountName == names[1]).All(p => p!.AccountId is null), "number 1 is not the number of the account of the owner");
    }

    [TestMethod]
    public void Plex_marks()
    {
        var marked = PlexIntegration.ParseMarked(JsonDocument.Parse("""{"ratingKey":"14","type":"episode","title":"Two Lanterns","grandparentTitle":"The Winter Parade","grandparentRatingKey":"11","parentIndex":1,"index":2,"viewCount":1,"lastViewedAt":1798251731}""").RootElement, "owner");
        Assert.AreEqual((-14L, "11", 1, 2, true, true), (marked!.ExternalId, marked.RatingKey, marked.SeasonNumber!.Value, marked.EpisodeNumber!.Value, marked.Completed, marked.IsMarked));
    }

    [TestMethod]
    public void Tautulli()
    {
        var plays = Read("tautulli-history").GetProperty("data").EnumerateArray().Select(row => TautulliIntegration.Parse(row.GetProperty("row_id").GetInt64(), row)!).ToDictionary(p => p.ExternalId);
        CollectionAssert.AllItemsAreNotNull(plays.Values);

        Assert.AreEqual(("Quiet Harbor", 1968, "2", "Anna", "anna_plex", 2001L, 5700, 99, true), (plays[5].Title, plays[5].Year!.Value, plays[5].RatingKey, plays[5].UserName, plays[5].AccountName, plays[5].AccountId!.Value, plays[5].DurationSeconds, plays[5].PercentComplete, plays[5].Completed));
        Assert.IsNull(plays[5].SeasonNumber, "a movie has empty texts instead of numbers");
        Assert.AreEqual((68, 1, false), (plays[6].DurationSeconds, plays[6].PercentComplete, plays[6].Completed));
        Assert.AreEqual(("The Winter Parade", "11", 1, 1, "A Lantern"), (plays[8].Title, plays[8].RatingKey, plays[8].SeasonNumber!.Value, plays[8].EpisodeNumber!.Value, plays[8].EpisodeTitle));
        Assert.IsFalse(plays[8].Completed, "halfway is not watched to the end");
        Assert.AreEqual(plays[8].GroupId, plays[9].GroupId, "the same person went on later");
        Assert.AreEqual("removed_user", plays[13].UserName, "a person who was removed has no friendly name");
        Assert.IsNull(plays[1].AccountId, "0 means that nobody was logged in");
    }

    [TestMethod]
    public void Seerr()
    {
        var requests = Read("seerr-request").GetProperty("results").EnumerateArray().Select(SeerrIntegration.Parse).OfType<RequestEntry>().ToList();
        Assert.HasCount(6, requests, "one of the seven was declined");
        var series = requests.Where(r => r.Kind == MediaKind.Series).OrderBy(r => r.Seasons[0]).ToList();
        CollectionAssert.AreEqual(new[] { 1, 2 }, series[0].Seasons.ToList());
        CollectionAssert.AreEqual(new[] { 3 }, series[1].Seasons.ToList());
        Assert.AreEqual((71471, "Anna Display", 2001L, "anna_plex"), (series[0].TvdbId!.Value, series[0].UserName, series[0].AccountId!.Value, series[0].AccountName));
        Assert.IsTrue(requests.Any(r => r is { UserName: "localuser", AccountId: null, AccountName: null }), "someone without an account in the media server");
    }

    [TestMethod]
    public void QBittorrent()
    {
        var torrents = Read("qbittorrent-torrents").EnumerateArray().Select(QBittorrentIntegration.Parse).ToList();
        Assert.IsTrue(torrents.All(t => t.Source == "tracker.lab.invalid"), "without the personal key that is in the address");
        Assert.AreEqual((DownloadState.Downloading, null, null), (torrents[0].State, torrents[0].FinishedAt, torrents[0].Category));
        Assert.AreEqual((DownloadState.Seeding, "radarr", 100, 36856152L), (torrents[1].State, torrents[1].Category, torrents[1].Percent, torrents[1].SizeBytes));
    }

    [TestMethod]
    public void NzbGet()
    {
        var history = Read("nzbget-history").GetProperty("result").EnumerateArray().Select(NzbGetIntegration.ParseFinished).ToDictionary(d => d.ExternalId);
        Assert.AreEqual((DownloadState.Finished, "/downloads/completed/Movies/Paper Orchard".Length > 0, 303000L), (history["1"].State, history["1"].Folder is not null, history["1"].SizeBytes));
        Assert.AreEqual(DownloadState.Failed, history["2"].State);
        Assert.AreEqual((DownloadState.Removed, "DELETED/COPY"), (history["3"].State, history["3"].Detail));
        Assert.AreEqual(6_300_000_000, history["7"].SizeBytes, "more than fits in 32 bits");

        var queued = Read("nzbget-listgroups").GetProperty("result").EnumerateArray().Select(NzbGetIntegration.ParseQueued).Single();
        Assert.AreEqual((DownloadState.Paused, 7_000_000_000, 0), (queued.State, queued.SizeBytes, queued.Percent));
    }

    private static JsonElement Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", $"{name}.json"))).RootElement;

    private static IEnumerable<JsonElement> Plex(string name, string list = "Metadata") => Read(name).GetProperty("MediaContainer").GetProperty(list).EnumerateArray();
}
