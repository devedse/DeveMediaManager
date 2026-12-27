using System.Collections.Concurrent;

namespace DeveMediaManager.FakeServices;

/// <param name="Account">The name of the account at Plex. Tautulli shows <paramref name="Name"/> instead.</param>
/// <param name="AccountId">The number of the account at Plex. Only the owner has another number in the server itself.</param>
public record FakePerson(string Name, string Account, long AccountId, bool IsOwner);

/// <param name="Episodes">How many episodes were made. Not all of them have to be on disk.</param>
public record FakeSeason(int Number, int Episodes, IReadOnlyList<int> OnDisk, long SizeBytes)
{
    /// <summary>When it came in. Null when that was together with the series.</summary>
    public DateTime? AddedAt { get; init; }

    /// <summary>The size of each file. Together they are exactly the size of the season, because that is how Sonarr counts.</summary>
    public long FileBytes => OnDisk.Count == 0 ? 0 : SizeBytes / OnDisk.Count;
}

/// <param name="IsManaged">False when it was copied to the media server by hand, so Radarr or Sonarr doesn't know it.</param>
public record FakeTitle(int Id, bool IsMovie, bool IsManaged, string Title, int Year, int DatabaseId, long SizeBytes, bool Is4K, bool IsBluray, DateTime AddedAt, IReadOnlyList<FakeSeason> Seasons,
    IReadOnlyList<string> Genres, IReadOnlyList<int> Tags, string Language, double Rating, int Minutes, string Certification, string Studio)
{
    /// <summary>For a series, which has two numbers. Sonarr says 0 as long as it doesn't know this one.</summary>
    public int TmdbId { get; init; } = !IsMovie && Id % 2 == 0 ? 600_000 + Id : 0;

    /// <summary>The media server can't find its files, so it is in the trash there.</summary>
    public bool IsInPlexTrash { get; init; }

    /// <summary>The media server takes it for the title with this number.</summary>
    public int? NumberInPlex { get; init; }

    /// <summary>What the media server calls it, when that is something else.</summary>
    public string? NameInPlex { get; init; }

    /// <summary>Radarr or Sonarr still has it, but can't find its files.</summary>
    public bool IsLostByManager { get; init; }

    /// <summary>The id in the media server, which is different from the one in Radarr or Sonarr.</summary>
    public int RatingKey => (IsMovie ? 10_000 : 50_000) + Id;

    /// <summary>Where it is in Plex. What was copied there by hand has a library of its own.</summary>
    public FakeSection Section => !IsMovie ? FakeSection.Shows : !IsManaged ? FakeSection.HomeVideos : Genres.Contains("Animation") ? FakeSection.Kids : FakeSection.Movies;

    /// <summary>Where its folder is. A service can have its titles in more than one place.</summary>
    public string Root { get; init; } = !IsMovie ? "/media/tv" : IsManaged ? "/media/movies" : "/media/home-videos";
    public string Folder => $"{Root}/{FolderName ?? (IsMovie ? $"{Title} ({Year})" : Title)}";

    /// <summary>When that isn't just its title. A title that gets another name stays in the same folder.</summary>
    public string? FolderName { get; init; }
    public string Quality => Is4K ? "Bluray-2160p" : IsBluray ? "Bluray-1080p" : "WEBDL-1080p";
    public string MovieFile => $"{Folder}/{Title} ({Year}) {Quality}.mkv";
    public string EpisodeFile(int season, int episode) => $"{Folder}/Season {season:00}/{Title} - S{season:00}E{episode:00}.mkv";
}

/// <summary>A library in Plex.</summary>
public record FakeSection(int Key, string Type, string Title)
{
    public static readonly FakeSection Movies = new(1, "movie", "Movies"), Shows = new(2, "show", "TV Shows"), Music = new(3, "artist", "Music"), HomeVideos = new(4, "movie", "Home videos"), Kids = new(5, "movie", "Kids");
    public static readonly FakeSection[] All = [Movies, Shows, Music, HomeVideos, Kids];
}

public record FakePlay(int Id, FakeTitle Title, FakePerson Person, DateTime StoppedAt, int Seconds, int Percent, int Season, int Episode)
{
    public bool IsFinished => Percent >= 85;
}

public record FakeRequest(int Id, FakeTitle Title, FakePerson Person, DateTime CreatedAt, IReadOnlyList<int> Seasons, bool IsDeclined);

public record FakeTorrent(string Name, string Folder, string Category, string Tracker, long SizeBytes, double Progress, string State, DateTime AddedAt, double Ratio)
{
    public IReadOnlyList<FakeTorrentFile> Files { get; init; } = [];

    /// <summary>The folder of its own, or its only file. When it has neither, the client says the folder that it shares with others.</summary>
    public string ContentPath => Files.Select(f => f.Path.Split('/')[0]).Distinct().ToList() is [var one] ? $"{Folder}/{one}" : Files.Count == 0 ? $"{Folder}/{Name}" : Folder;
    public string Hash { get; init; } = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(Name)));
}

/// <param name="Path">Below the folder of the torrent.</param>
/// <param name="LibraryPath">The file in the library that is a hard link to this one. Null when there is none.</param>
/// <param name="IsCopied">The one in the library has the same contents, but takes up space of its own.</param>
public record FakeTorrentFile(string Path, long SizeBytes, string? LibraryPath = null, bool IsCopied = false);

public record FakeUsenetDownload(int Id, string Name, string Category, long SizeBytes, string Status, DateTime FinishedAt)
{
    /// <summary>What Radarr and Sonarr call it.</summary>
    public string DownloadId => $"{Id:x8}0000400080000000000000{Id:x10}"[..32];

    /// <summary>Someone added it to NZBGet without Radarr or Sonarr.</summary>
    public bool IsByHand { get; init; }

    /// <summary>What is still in its folder.</summary>
    public IReadOnlyList<FakeTorrentFile> Files { get; init; } = [];
}

/// <summary>Something that Radarr or Sonarr took over from a download.</summary>
public record FakeImport(long Id, bool IsMovie, int TitleId, string DownloadId, string SourceTitle, string DroppedPath, DateTime At);

/// <param name="Problem">Why it can't be imported.</param>
/// <param name="SeriesId">With the season: what it is a download of. While it waits here, Sonarr takes its files over again as soon as they are gone.</param>
public record FakeQueued(int Id, bool IsMovie, string DownloadId, string Title, string OutputPath, string? Problem, int? SeriesId = null, int? Season = null);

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
    Moved,

    /// <summary>It stops halfway through its answer.</summary>
    Dropped,

    /// <summary>It doesn't know the key anymore.</summary>
    Refused,

    /// <summary>It takes its time for every answer.</summary>
    Slow,

    /// <summary>Its error repeats what it was asked, with the key in it.</summary>
    Talkative,

    /// <summary>The disk with its files isn't there. It still says that removing something went well, and forgets it.</summary>
    NoDisk
}

/// <summary>A made-up library with made-up people, and the same every time so tests and screenshots are repeatable.</summary>
public sealed partial class FakeLibrary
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

    public List<FakeTitle> Titles { get; set; } = [];
    public List<FakePlay> Plays { get; } = [];

    /// <summary>What the owner marked as watched in the media server, without playing it.</summary>
    public List<FakePlay> Marked { get; } = [];
    public List<FakeRequest> Requests { get; private set; } = [];
    public List<FakeTorrent> Torrents { get; private set; } = [];
    public List<FakeUsenetDownload> Usenet { get; } = [];

    /// <summary>Tautulli was installed later than the media server, so it doesn't know what was watched before this.</summary>
    public DateTime TautulliSince { get; init; }

    /// <summary>Makes a service misbehave, by its path, e.g. "radarr".</summary>
    public ConcurrentDictionary<string, FakeFault> Faults { get; } = [];

    /// <summary>For what happens exactly while a service is asked for something, such as "GET /radarr/api/v3/queue".</summary>
    public Action<string>? OnRequest { get; set; }

    /// <summary>How the media server is recognized, also when it is at another address.</summary>
    public string PlexServerId { get; init; } = "0123456789abcdef0123456789abcdef01234567";

    internal ConcurrentDictionary<string, bool> Waiting { get; } = [];

    /// <summary>Whether someone waits for an answer of a slow service.</summary>
    public bool IsWaiting(string service) => Waiting.GetValueOrDefault(service);

    public bool IsKnownToTautulli(FakePlay play) => play.StoppedAt >= TautulliSince;

    public static FakeLibrary Create(DateTime now, int movies = 180, int series = 60)
    {
        var random = new Random(42);
        var library = new FakeLibrary { TautulliSince = now.AddDays(-640) };
        var gone = new List<FakeTitle>();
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
                return new FakeSeason(season.Number, season.Episodes, episodes, episodes.Count * (long)((is4K ? 5.5 : 1.7) * (0.7 + random.NextDouble() * 0.6) * Gigabyte));
            }).ToList();
            // Of a few, the newest season came in long after the rest.
            if (i % 7 == 3 && seasons.Count > 2) seasons[^1] = seasons[^1] with { AddedAt = addedAt.AddDays((now - addedAt).TotalDays * 0.8) };
            var size = isMovie ? (long)((is4K ? 45 : 9) * (0.5 + random.NextDouble()) * Gigabyte) : seasons.Sum(s => s.SizeBytes);
            var title = new FakeTitle(id, isMovie, i % 29 != 28, name, random.Next(1978, now.Year + 1), (isMovie ? 900_000 : 700_000) + id, size, is4K, isBluray, addedAt, seasons,
                Pick(AllGenres, random.Next(1, 4)), i % 9 == 4 ? [random.Next(1, TagNames.Length + 1)] : [], Languages[random.Next(Languages.Length)], Math.Round(4.8 + random.NextDouble() * 4.3, 1),
                isMovie ? random.Next(82, 171) : random.Next(3) == 0 ? 24 : 48, (isMovie ? MovieRatings : SeriesRatings)[random.Next(5)], isMovie ? Studios[random.Next(Studios.Length)] : Networks[random.Next(Networks.Length)]);

            // Some titles were deleted since: they are only left in the watch history.
            var isGone = i % 17 == 16;
            if (!isGone) library.Titles.Add(title);
            else gone.Add(title);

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
        library.AddDownloads(gone, now);
        // Radarr and Sonarr count up, so what was imported later has a higher number.
        library.Imports = library.Imports.OrderBy(import => import.At).Select((import, i) => import with { Id = i + 1 }).ToList();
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
        var index = Torrents.Count;
        var isBusy = index % 37 == 11;
        var state = isBusy ? "downloading" : random.Next(8) == 0 ? "stoppedUP" : "stalledUP";
        var season = title.Seasons.FirstOrDefault(s => s.OnDisk.Count > 0);
        var name = $"{title.Title.Replace(' ', '.')}.{(title.IsMovie ? title.Year : $"S{season?.Number ?? 1:00}")}.{(title.Is4K ? "2160p" : "1080p")}";
        // Most are still in use. Of some the library has a better version by now, and of some seasons a part was removed.
        var isUpgraded = index % 5 == 3 || isBusy;
        // A corrected version of a movie can be exactly as big as the one that it replaces.
        var isCorrected = isUpgraded && !isBusy && title.IsMovie && index % 2 == 1;
        List<FakeTorrentFile> files = title.IsMovie
            ? [new($"{name}/{name}.mkv", isUpgraded && !isCorrected ? title.SizeBytes / 5 * 3 : title.SizeBytes, isUpgraded ? null : title.MovieFile)]
            : [.. (season?.OnDisk ?? []).Select((episode, i) => new FakeTorrentFile($"{name}/{name.Replace($"S{season!.Number:00}", $"S{season.Number:00}E{episode:00}")}.mkv", season.SizeBytes / season.OnDisk.Count / 5 * (isUpgraded ? 3 : 5), isUpgraded || (index % 4 == 1 && i % 3 != 0) ? null : title.EpisodeFile(season.Number, episode)))];
        files.Add(new FakeTorrentFile($"{name}/{name}.nfo", 4_321));
        var torrent = new FakeTorrent(name, $"/downloads/{(title.IsMovie ? "movies" : "tv")}", title.IsMovie ? "radarr" : "sonarr", Trackers[random.Next(Trackers.Length)], files.Sum(f => f.SizeBytes), isBusy ? 0.43 : 1, state,
            isBusy ? now.AddHours(-2) : title.AddedAt.AddHours(-3), isBusy ? 0.02 : Math.Round(random.NextDouble() * random.NextDouble() * 12, 2)) { Files = files };
        Torrents.Add(torrent);
        if (!isBusy && title.IsManaged) AddImports(title, torrent.Hash.ToUpperInvariant(), torrent.Name, files.Where(f => f.Path.EndsWith(".mkv")).Select(f => $"{torrent.Folder}/{f.Path}"), title.AddedAt);
        if (isUpgraded && !isBusy && title.IsManaged)
        {
            var better = $"{name}.{(isCorrected ? "REPACK" : "BluRay")}";
            AddImports(title, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(better))), better, files.Where(f => f.Path.EndsWith(".mkv")).Select(f => $"{torrent.Folder}/{f.Path.Replace(name, better)}"), title.AddedAt.AddDays((now - title.AddedAt).TotalDays / 2));
        }
    }

    private void AddUsenet(FakeTitle title, Random random)
    {
        var download = new FakeUsenetDownload(Usenet.Count + 1, $"{title.Title.Replace(' ', '.')}.{title.Year}.{(title.Is4K ? "2160p" : "1080p")}.WEB", title.IsMovie ? "movies" : "tv", title.SizeBytes, random.Next(9) == 0 ? "FAILURE/PAR" : "SUCCESS/ALL", title.AddedAt.AddMinutes(-10));
        // After an import nothing is left most of the time, and sometimes a few small files.
        if (download.Status.StartsWith("FAILURE")) download = download with { Files = [new($"{download.Name}.part01.rar", title.SizeBytes / 3), new($"{download.Name}.part02.rar", title.SizeBytes / 5)] };
        else if (download.Id % 4 == 1) download = download with { Files = [new($"{download.Name}.nfo", 3_210), new("sample/sample.mkv", 40L << 20)] };
        Usenet.Add(download);
        if (download.Status.StartsWith("SUCCESS") && title.IsManaged) AddImports(title, download.DownloadId.ToUpperInvariant(), download.Name, [$"/downloads/completed/{download.Category}/{download.Name}/{download.Name}.mkv"], title.AddedAt);
    }

    private void AddImports(FakeTitle title, string downloadId, string source, IEnumerable<string> files, DateTime at) =>
        Imports.AddRange(files.Select((file, i) => new FakeImport(Imports.Count + 1 + i, title.IsMovie, title.Id, downloadId, source, file, at)).ToList());
}
