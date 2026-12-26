using System.Collections.Concurrent;

namespace DeveMediaManager.FakeServices;

/// <param name="Account">The name of the account at Plex. Tautulli shows <paramref name="Name"/> instead.</param>
/// <param name="AccountId">The number of the account at Plex. Only the owner has another number in the server itself.</param>
public record FakePerson(string Name, string Account, long AccountId, bool IsOwner);

/// <param name="Episodes">How many episodes were made. Not all of them have to be on disk.</param>
public record FakeSeason(int Number, int Episodes, IReadOnlyList<int> OnDisk, long SizeBytes);

/// <param name="IsManaged">False when it was copied to the media server by hand, so Radarr or Sonarr doesn't know it.</param>
public record FakeTitle(int Id, bool IsMovie, bool IsManaged, string Title, int Year, int DatabaseId, long SizeBytes, bool Is4K, bool IsBluray, DateTime AddedAt, IReadOnlyList<FakeSeason> Seasons,
    IReadOnlyList<string> Genres, IReadOnlyList<int> Tags, string Language, double Rating, int Minutes, string Certification, string Studio)
{
    /// <summary>The id in the media server, which is different from the one in Radarr or Sonarr.</summary>
    public int RatingKey => (IsMovie ? 10_000 : 50_000) + Id;

    public string Folder => IsMovie ? $"/media/movies/{Title} ({Year})" : $"/media/tv/{Title}";
    public string Quality => Is4K ? "Bluray-2160p" : IsBluray ? "Bluray-1080p" : "WEBDL-1080p";
    public string MovieFile => $"{Folder}/{Title} ({Year}) {Quality}.mkv";
    public string EpisodeFile(int season, int episode) => $"{Folder}/Season {season:00}/{Title} - S{season:00}E{episode:00}.mkv";
}

public record FakePlay(int Id, FakeTitle Title, FakePerson Person, DateTime StoppedAt, int Seconds, int Percent, int Season, int Episode)
{
    public bool IsFinished => Percent >= 85;
}

public record FakeRequest(int Id, FakeTitle Title, FakePerson Person, DateTime CreatedAt, IReadOnlyList<int> Seasons, bool IsDeclined);

public record FakeTorrent(string Name, string Folder, string Category, string Tracker, long SizeBytes, double Progress, string State, DateTime AddedAt, double Ratio);

public record FakeUsenetDownload(int Id, string Name, string Category, long SizeBytes, string Status, DateTime FinishedAt);

/// <summary>What can go wrong with a service.</summary>
public enum FakeFault
{
    /// <summary>It doesn't answer, e.g. because it is restarting.</summary>
    Down,

    /// <summary>It answers as if there is nothing at all, which some services do while they start.</summary>
    Empty,

    /// <summary>It leaves out a part of the list.</summary>
    Incomplete,

    /// <summary>It answers with something else than expected.</summary>
    Odd,

    /// <summary>It lives below another base path now.</summary>
    Moved
}

/// <summary>A made-up library with made-up people, and the same every time so tests and screenshots are repeatable.</summary>
public sealed class FakeLibrary
{
    private const long Gigabyte = 1L << 30;
    public static readonly FakePerson[] People =
    [
        new("Alex", "alex_plex", 4001, true), new("Charlie", "charlie_plex", 4002, false), new("Kim", "kim_plex", 4003, false), new("Noa", "noa_plex", 4004, false), new("Robin", "robin_plex", 4005, false), new("Sam", "sam_plex", 4006, false)
    ];

    public static readonly string[] TagNames = ["keep", "kids", "favorites"];
    private static readonly string[] First = ["Copper", "Quiet", "Paper", "Winter", "Hollow", "Silver", "Distant", "Velvet", "Broken", "Golden", "Hidden", "Crimson", "Northern", "Midnight", "Glass", "Wandering"];
    private static readonly string[] Second = ["Harbor", "Orchard", "Lanterns", "Meridian", "Cartographer", "Signal", "Lighthouse", "Parade", "Clockmaker", "Tide", "Archive", "Garden", "Expedition", "Frequency", "Carousel", "Summit"];
    private static readonly string[] AllGenres = ["Action", "Adventure", "Animation", "Comedy", "Crime", "Documentary", "Drama", "Family", "Fantasy", "Horror", "Mystery", "Romance", "Science Fiction", "Thriller"];
    private static readonly string[] Languages = ["English", "English", "English", "English", "English", "English", "French", "Japanese", "Spanish", "Dutch"];
    private static readonly string[] MovieRatings = ["G", "PG", "PG-13", "PG-13", "R"];
    private static readonly string[] SeriesRatings = ["TV-G", "TV-PG", "TV-14", "TV-14", "TV-MA"];
    private static readonly string[] Studios = ["Northlight Pictures", "Blue Kettle Films", "Harbor Street", "Tall Pine Studios", "Marble Arch Media"];
    private static readonly string[] Networks = ["Channel Nine", "Streamly", "Orbit+", "Public One"];
    private static readonly string[] Trackers = ["tracker.alpha.example", "tracker.alpha.example", "announce.beta.example", "tracker.gamma.example"];

    public List<FakeTitle> Titles { get; } = [];
    public List<FakePlay> Plays { get; } = [];

    /// <summary>What the owner marked as watched in the media server, without playing it.</summary>
    public List<FakePlay> Marked { get; } = [];
    public List<FakeRequest> Requests { get; } = [];
    public List<FakeTorrent> Torrents { get; } = [];
    public List<FakeUsenetDownload> Usenet { get; } = [];

    /// <summary>Tautulli was installed later than the media server, so it doesn't know what was watched before this.</summary>
    public DateTime TautulliSince { get; init; }

    /// <summary>Makes a service misbehave, by its path, e.g. "radarr".</summary>
    public ConcurrentDictionary<string, FakeFault> Faults { get; } = [];

    public bool IsKnownToTautulli(FakePlay play) => play.StoppedAt >= TautulliSince;

    public static FakeLibrary Create(DateTime now, int movies = 180, int series = 60)
    {
        var random = new Random(42);
        var library = new FakeLibrary { TautulliSince = now.AddDays(-640) };
        for (var i = 0; i < movies + series; i++)
        {
            var isMovie = i < movies;
            var id = isMovie ? i + 1 : i - movies + 1;
            var name = $"{First[i * 7 % First.Length]} {Second[(i * 5 + i / First.Length) % Second.Length]}{(i >= First.Length * Second.Length ? $" {i / (First.Length * Second.Length) + 1}" : "")}";
            var addedAt = now.AddDays(-random.Next(5, 1100)).AddMinutes(-random.Next(1440));
            var is4K = random.Next(4) == 0;
            var isBluray = random.Next(2) == 0;
            var made = isMovie ? [] : Enumerable.Range(1, random.Next(1, 8)).Select(number => (Number: number, Episodes: random.Next(6, 24))).ToList();
            var seasons = made.Select(season =>
            {
                // Of some series the first season was watched and removed again, and of others the newest one isn't complete yet.
                IEnumerable<int> onDisk = Enumerable.Range(1, season.Episodes);
                if (i % 6 == 1 && season.Number == 1 && made.Count > 1) onDisk = [];
                if (i % 5 == 2 && season.Number == made.Count) onDisk = onDisk.SkipLast(3);
                var episodes = onDisk.ToList();
                return new FakeSeason(season.Number, season.Episodes, episodes, (long)(episodes.Count * (is4K ? 5.5 : 1.7) * (0.7 + random.NextDouble() * 0.6) * Gigabyte));
            }).ToList();
            var size = isMovie ? (long)((is4K ? 45 : 9) * (0.5 + random.NextDouble()) * Gigabyte) : seasons.Sum(s => s.SizeBytes);
            var title = new FakeTitle(id, isMovie, i % 29 != 28, name, random.Next(1978, now.Year + 1), (isMovie ? 900_000 : 700_000) + id, size, is4K, isBluray, addedAt, seasons,
                Pick(AllGenres, random.Next(1, 4)), i % 9 == 4 ? [random.Next(1, TagNames.Length + 1)] : [], Languages[random.Next(Languages.Length)], Math.Round(4.8 + random.NextDouble() * 4.3, 1),
                isMovie ? random.Next(82, 171) : random.Next(3) == 0 ? 24 : 48, (isMovie ? MovieRatings : SeriesRatings)[random.Next(5)], isMovie ? Studios[random.Next(Studios.Length)] : Networks[random.Next(Networks.Length)]);

            // Some titles were deleted since: they are only left in the watch history.
            var isGone = i % 17 == 16;
            if (!isGone) library.Titles.Add(title);

            var requester = random.Next(5) < 3 ? People[random.Next(People.Length)] : null;
            if (requester is not null && !isGone)
            {
                var requestedAt = addedAt.AddHours(-random.Next(1, 200));
                var half = (seasons.Count + 1) / 2;
                library.AddRequest(title, requester, requestedAt, seasons.Take(half).Select(s => s.Number));
                if (seasons.Count > 2) library.AddRequest(title, People[random.Next(People.Length)], requestedAt.AddDays(random.Next(1, 60)) is var later && later < now ? later : now, seasons.Skip(half).Select(s => s.Number));
                if (i % 13 == 3) library.AddRequest(title, People[(Array.IndexOf(People, requester) + 1) % People.Length], requestedAt.AddDays(-3), seasons.Select(s => s.Number), isDeclined: true);
            }

            if (!isGone && random.Next(5) < 2) library.AddTorrent(title, random, now);
            else if (!isGone && random.Next(3) == 0) library.AddUsenet(title, random);

            if (random.Next(4) == 0)
            {
                // Nobody ever watched it here. The owner may have seen it somewhere else.
                if (i % 5 == 0 && !isGone) library.Marked.Add(new FakePlay(0, title, People[0], addedAt.AddDays(2) is var marked && marked < now ? marked : now, 0, 100, isMovie ? 0 : 1, isMovie ? 0 : 1));
                continue;
            }

            foreach (var viewer in People.Where(p => p == requester ? random.Next(5) > 0 : random.Next(4) == 0).ToList())
            {
                var start = addedAt.AddDays(random.NextDouble() * Math.Max(1, (now - addedAt).TotalDays * 0.8));
                if (isMovie) library.AddPlay(title, viewer, start, random.Next(5) == 0 ? random.Next(2, 60) : random.Next(92, 101), 0, 0, now);
                else library.AddBinge(title, viewer, start, random, now);
            }
        }

        library.Usenet.Add(new FakeUsenetDownload(library.Usenet.Count + 1, "Forgotten.Parade.2011.1080p.WEB", "movies", 11 * Gigabyte, "FAILURE/HEALTH", now.AddDays(-12)));
        library.Usenet.Add(new FakeUsenetDownload(library.Usenet.Count + 1, "Second.Lantern.S02E04.1080p.WEB", "tv", 2 * Gigabyte, "DELETED/COPY", now.AddDays(-3)));
        return library;

        IReadOnlyList<string> Pick(string[] from, int count) => Enumerable.Range(0, count).Select(_ => from[random.Next(from.Length)]).Distinct().Order().ToList();
    }

    public void AddPlay(FakeTitle title, FakePerson viewer, DateTime at, int percent, int season, int episode, DateTime now)
    {
        if (at >= now) return;
        var evening = at.Date.AddHours(17 + at.Hour % 7).AddMinutes(at.Minute);
        Plays.Add(new FakePlay(Plays.Count + 1, title, viewer, evening < now ? evening : at, title.Minutes * 60 * percent / 100, percent, season, episode));
    }

    private void AddBinge(FakeTitle title, FakePerson viewer, DateTime start, Random random, DateTime now)
    {
        var remaining = random.Next(3, 60);
        var at = start;
        foreach (var (season, episode) in title.Seasons.SelectMany(s => Enumerable.Range(1, s.Episodes).Select(e => (s.Number, e))))
        {
            if (remaining-- == 0) return;
            AddPlay(title, viewer, at, random.Next(12) == 0 ? random.Next(2, 70) : 98, season, episode, now);
            at = random.Next(3) == 0 ? at.AddDays(random.Next(1, 9)) : at.AddMinutes(title.Minutes);
        }
    }

    private void AddRequest(FakeTitle title, FakePerson person, DateTime at, IEnumerable<int> seasons, bool isDeclined = false) => Requests.Add(new FakeRequest(Requests.Count + 1, title, person, at, seasons.ToList(), isDeclined));

    private void AddTorrent(FakeTitle title, Random random, DateTime now)
    {
        var isBusy = Torrents.Count % 37 == 36;
        var state = isBusy ? "downloading" : random.Next(8) == 0 ? "stoppedUP" : "stalledUP";
        Torrents.Add(new FakeTorrent($"{title.Title.Replace(' ', '.')}.{(title.IsMovie ? title.Year : "S01")}.{(title.Is4K ? "2160p" : "1080p")}", $"/downloads/{(title.IsMovie ? "movies" : "tv")}", title.IsMovie ? "radarr" : "sonarr",
            Trackers[random.Next(Trackers.Length)], title.SizeBytes, isBusy ? 0.43 : 1, state, isBusy ? now.AddHours(-2) : title.AddedAt.AddHours(-3), isBusy ? 0.02 : Math.Round(random.NextDouble() * random.NextDouble() * 12, 2)));
    }

    private void AddUsenet(FakeTitle title, Random random) => Usenet.Add(new FakeUsenetDownload(Usenet.Count + 1, $"{title.Title.Replace(' ', '.')}.{title.Year}.{(title.Is4K ? "2160p" : "1080p")}.WEB", title.IsMovie ? "movies" : "tv", title.SizeBytes,
        random.Next(9) == 0 ? "FAILURE/PAR" : "SUCCESS/ALL", title.AddedAt.AddMinutes(-10)));
}
