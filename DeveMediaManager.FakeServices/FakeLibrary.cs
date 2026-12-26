namespace DeveMediaManager.FakeServices;

public record FakeSeason(int Number, int Episodes, long SizeBytes);

public record FakeTitle(int Id, bool IsMovie, string Title, int Year, int DatabaseId, long SizeBytes, string Quality, DateTime AddedAt, IReadOnlyList<FakeSeason> Seasons)
{
    /// <summary>The id in the media server, which is different from the one in Radarr or Sonarr.</summary>
    public int RatingKey => (IsMovie ? 10_000 : 50_000) + Id;
}

public record FakePlay(int Id, FakeTitle Title, string User, DateTime StoppedAt, int Seconds, int Percent, int Season, int Episode);

public record FakeRequest(FakeTitle Title, string User, DateTime CreatedAt);

/// <summary>A made-up library with made-up people, and the same every time so tests and screenshots are repeatable.</summary>
public sealed record FakeLibrary(IReadOnlyList<FakeTitle> Titles, IReadOnlyList<FakePlay> Plays, IReadOnlyList<FakeRequest> Requests)
{
    private const long Gigabyte = 1L << 30;
    private static readonly string[] People = ["Alex", "Charlie", "Kim", "Noa", "Robin", "Sam"];
    private static readonly string[] First = ["Copper", "Quiet", "Paper", "Winter", "Hollow", "Silver", "Distant", "Velvet", "Broken", "Golden", "Hidden", "Crimson", "Northern", "Midnight", "Glass", "Wandering"];
    private static readonly string[] Second = ["Harbor", "Orchard", "Lanterns", "Meridian", "Cartographer", "Signal", "Lighthouse", "Parade", "Clockmaker", "Tide", "Archive", "Garden", "Expedition", "Frequency", "Carousel", "Summit"];

    public static FakeLibrary Create(DateTime now, int movies = 180, int series = 60)
    {
        var random = new Random(42);
        var titles = new List<FakeTitle>();
        var plays = new List<FakePlay>();
        var requests = new List<FakeRequest>();

        for (var i = 0; i < movies + series; i++)
        {
            var isMovie = i < movies;
            var id = isMovie ? i + 1 : i - movies + 1;
            var name = $"{(i % 3 == 0 ? "The " : "")}{First[i * 7 % First.Length]} {Second[(i * 5 + i / First.Length) % Second.Length]}";
            var addedAt = now.AddDays(-random.Next(5, 1100)).AddMinutes(-random.Next(1440));
            var isLarge = random.Next(4) == 0;
            var seasons = isMovie ? [] : Enumerable.Range(1, random.Next(1, 8)).Select(number =>
            {
                var episodes = random.Next(6, 24);
                return new FakeSeason(number, episodes, (long)(episodes * (isLarge ? 5.5 : 1.7) * (0.7 + random.NextDouble() * 0.6) * Gigabyte));
            }).ToList();
            var size = isMovie ? (long)((isLarge ? 45 : 9) * (0.5 + random.NextDouble()) * Gigabyte) : seasons.Sum(s => s.SizeBytes);
            var title = new FakeTitle(id, isMovie, name, random.Next(1978, now.Year + 1), (isMovie ? 900_000 : 700_000) + id, size, isLarge ? "Bluray-2160p" : random.Next(2) == 0 ? "WEBDL-1080p" : "Bluray-1080p", addedAt, seasons);
            // Some titles were deleted since: they are only left in the watch history.
            var isGone = i % 17 == 16;
            if (!isGone) titles.Add(title);

            var requester = random.Next(5) < 3 ? People[random.Next(People.Length)] : null;
            if (requester is not null && !isGone) requests.Add(new FakeRequest(title, requester, addedAt.AddHours(-random.Next(1, 200))));
            if (random.Next(4) == 0) continue; // Nobody ever watched it.

            var viewers = People.Where(p => p == requester ? random.Next(5) > 0 : random.Next(4) == 0).ToList();
            foreach (var viewer in viewers)
            {
                var start = addedAt.AddDays(random.NextDouble() * Math.Max(1, (now - addedAt).TotalDays * 0.8));
                if (isMovie) AddPlay(title, viewer, start, random.Next(5) == 0 ? random.Next(5, 60) : random.Next(92, 101), 0, 0, 6600);
                else AddBinge(title, viewer, start);
            }
        }

        return new FakeLibrary(titles, plays, requests);

        void AddBinge(FakeTitle title, string viewer, DateTime start)
        {
            var remaining = random.Next(3, 60);
            var at = start;
            foreach (var (season, episode) in title.Seasons.SelectMany(s => Enumerable.Range(1, s.Episodes).Select(e => (s.Number, e))))
            {
                if (remaining-- == 0) return;
                AddPlay(title, viewer, at, random.Next(12) == 0 ? random.Next(10, 70) : 98, season, episode, 2700);
                at = random.Next(3) == 0 ? at.AddDays(random.Next(1, 9)) : at.AddMinutes(48);
            }
        }

        void AddPlay(FakeTitle title, string viewer, DateTime at, int percent, int season, int episode, int length)
        {
            if (at >= now) return;
            plays.Add(new FakePlay(plays.Count + 1, title, viewer, at.Date.AddHours(17 + at.Hour % 7).AddMinutes(at.Minute) is var evening && evening < now ? evening : at, length * percent / 100, percent, season, episode));
        }
    }
}
