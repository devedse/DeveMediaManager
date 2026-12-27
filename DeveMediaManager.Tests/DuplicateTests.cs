using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Data;
using DeveMediaManager.Duplicates;
using Microsoft.EntityFrameworkCore;

namespace DeveMediaManager.Tests;

/// <summary>The same file twice on the disk, which becomes one file with two names.</summary>
[TestClass]
public class DuplicateTests
{
    private const int Size = 3 << 20;

    private static async Task<(TestApp App, HttpClient Client)> StartAsync()
    {
        var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        (await client.PutAsJsonAsync("/api/features/duplicates", new { enabled = true, options = new { hour = 4, everyDays = 7, minimumMegabytes = 1 } })).EnsureSuccessStatusCode();
        return (app, client);
    }

    /// <param name="at">The place of the only byte that is different from the others. Null when it is the same.</param>
    private static string Create(TestApp app, string name, int? at = null, int size = Size, int hoursOld = 48)
    {
        var path = $"{app.MediaDirectory}/{name}";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[size];
        new Random(1).NextBytes(bytes);
        if (at is { } place) bytes[place]++;
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hoursOld));
        return path;
    }

    private static void Link(string path, string original)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.CreateHardLink(path, original);
    }

    private static string? IdOf(string path) => Disk.FileFacts.Read(path)?.FileId;

    private static async Task<List<DuplicateEndpoints.SetDto>> CheckAsync(TestApp app, HttpClient client)
    {
        (await client.PostAsync("/api/duplicates/check", null)).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        return (await client.GetFromJsonAsync<DuplicateEndpoints.DuplicatesDto>("/api/duplicates", TestApp.Json))!.Sets.ToList();
    }

    private static async Task<Activity> LinkAsync(TestApp app, HttpClient client, int id)
    {
        var last = await app.LastActivityAsync();
        (await client.PostAsJsonAsync("/api/duplicates/link", new[] { id })).EnsureSuccessStatusCode();
        return (await app.FinishJobsAsync(last)).Single();
    }

    [TestMethod]
    public async Task Copies_become_links_and_every_name_stays()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var movie = Create(app, "library/Quiet Harbor/movie.mkv");
        var copy = Create(app, "downloads/quiet.harbor.mkv");
        var third = Create(app, "backup/quiet.mkv");
        Link($"{app.MediaDirectory}/downloads/second-name.mkv", copy);
        Create(app, "library/other.mkv", size: Size + 1);

        var set = (await CheckAsync(app, client)).Single();
        Assert.AreEqual((3, 2L * Size, Size, DuplicateState.Found, 4), (set.Copies, set.FreesBytes, (int)set.SizeBytes, set.State, set.Files.Count));
        Assert.AreEqual(3, new[] { movie, copy, third }.Select(IdOf).Distinct().Count(), "looking changes nothing");

        var bytes = await File.ReadAllBytesAsync(movie);
        var activity = await LinkAsync(app, client, set.Id);
        Assert.AreEqual((ActivityStatus.Succeeded, ActivityKind.Duplicates, 2L * Size), (activity.Status, activity.Kind, activity.BytesFreed), activity.Summary);
        var names = new[] { movie, copy, third, $"{app.MediaDirectory}/downloads/second-name.mkv" };
        Assert.AreEqual(1, names.Select(IdOf).Distinct().Count());
        Assert.AreEqual(4, Disk.FileFacts.Read(movie)!.Value.Links);
        foreach (var name in names) CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(name));
        Assert.IsTrue(activity.Steps.Count(s => s.Path is not null && names.Contains(s.Path)) >= 3, "every link is in the history");
        Assert.IsFalse(Directory.EnumerateFiles(app.MediaDirectory, "*.dmm-link", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Any());
        Assert.AreEqual(0, (await CheckAsync(app, client)).Count);
    }

    [TestMethod]
    public async Task One_different_byte_somewhere_keeps_them_apart()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var one = Create(app, "a.mkv");
        // Not in one of the pieces that are compared first.
        var other = Create(app, "b.mkv", at: Size / 4);
        Create(app, "c.mkv", at: 10); // And this one is.
        var set = (await CheckAsync(app, client)).Single();
        Assert.AreEqual(2, set.Files.Count);
        var found = await app.QueryAsync(db => db.Activities.Include(a => a.Steps).Where(a => a.Title == "Look for duplicates").OrderByDescending(a => a.Id).FirstAsync());
        Assert.AreEqual(1, found.Steps.Count(s => s.Message == "1 file has the same size as another file, but different contents"), string.Join("\n", found.Steps.Select(s => s.Message)));
        var activity = await LinkAsync(app, client, set.Id);
        Assert.AreEqual((ActivityStatus.Warning, 0L), (activity.Status, activity.BytesFreed), activity.Summary);
        Assert.AreNotEqual(IdOf(one), IdOf(other));
        Assert.AreEqual(1, (await File.ReadAllBytesAsync(one)).Zip(await File.ReadAllBytesAsync(other)).Count(pair => pair.First != pair.Second));

        // It remembers that, and doesn't offer it again.
        Assert.AreEqual((DuplicateState.Different, 0L), (await CheckAsync(app, client)).Select(s => (s.State, s.FreesBytes)).Single());
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddHours(-5));
        Assert.AreEqual(DuplicateState.Found, (await CheckAsync(app, client)).Single().State, "until one of them changes");
    }

    [TestMethod]
    public async Task What_is_still_being_written_is_left_alone()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        Create(app, "a.mkv");
        Create(app, "just-now.mkv", hoursOld: 0);
        Create(app, "downloading.mkv.!qB");
        Create(app, "@eaDir/thumbnail.mkv");
        Create(app, "small-1.mkv", size: 1000);
        Create(app, "small-2.mkv", size: 1000);
        // As a link, a backup would change together with the original.
        foreach (var name in new[] { "server.vmdk", "backup/server.vmdk", "database.db", "backup/database.db", "without-an-ending", "backup/without-an-ending" }) Create(app, name);
        Assert.AreEqual(0, (await CheckAsync(app, client)).Count);
    }

    [TestMethod]
    [DataRow("a.mkv", true)]
    [DataRow("a.MP3", true)]
    [DataRow("a.r00", true)]
    [DataRow("a.R07", true)]
    [DataRow("a.001", true)]
    [DataRow("a.part01.rar", true)]
    [DataRow("a.iso", true)]
    [DataRow("a.img", false)]
    [DataRow("a.rxx", false)]
    [DataRow("a.qcow2", false)]
    [DataRow("a.sqlite", false)]
    [DataRow("r00", false)]
    public void Only_what_never_changes_becomes_a_link(string name, bool expected) => Assert.AreEqual(expected, DuplicateFinder.NeverChanges($"/media/{name}"));

    [TestMethod]
    public void Whoever_could_read_a_file_can_still_read_it_as_a_link()
    {
        Disk.FileFacts With(string access) => new("1-1", "1", 1, 1, DateTime.UnixEpoch, access);
        foreach (var (original, copy, expected) in new[]
        {
            ("1:1 644", "2:2 600", true), ("1:1 644", "2:2 644", true), ("1:1 640", "1:1 640", true), ("1:1 640", "1:1 600", true), ("1:1 100664", "2:2 640", true), ("", "", true),
            ("1:1 640", "2:1 640", false), ("1:1 640", "1:1 644", false), ("1:1 600", "1:1 640", false), ("1:1 0", "1:1 40", false)
        }) Assert.AreEqual(expected, With(original).IsAsReadableAs(With(copy)), $"{original} instead of {copy}");
    }

    [TestMethod]
    public async Task The_one_that_everyone_can_read_is_the_one_that_stays()
    {
        if (OperatingSystem.IsWindows()) return;
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var mine = Create(app, "a.mkv");
        Link($"{app.MediaDirectory}/a-second-name.mkv", mine);
        var everyones = Create(app, "b.mkv");
        File.SetUnixFileMode(mine, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetUnixFileMode(everyones, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        var set = (await CheckAsync(app, client)).Single();
        Assert.AreEqual(DuplicateState.Found, set.State);
        var id = IdOf(everyones);
        Assert.AreEqual(ActivityStatus.Succeeded, (await LinkAsync(app, client, set.Id)).Status);
        Assert.AreEqual((id, id), (IdOf(mine), IdOf(everyones)));
    }

    [TestMethod]
    public async Task A_file_that_changed_after_it_was_found_stays_as_it_is()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var one = Create(app, "a.mkv");
        var other = Create(app, "b.mkv");
        var set = (await CheckAsync(app, client)).Single();
        Create(app, set.Files[1].Path[(app.MediaDirectory.Length + 1)..], at: 5, hoursOld: 1);
        var activity = await LinkAsync(app, client, set.Id);
        Assert.AreEqual((ActivityStatus.Failed, 0L), (activity.Status, activity.BytesFreed));
        StringAssert.Contains(activity.Summary, "has changed since the last check");
        Assert.AreNotEqual(IdOf(one), IdOf(other));
    }

    [TestMethod]
    public async Task Only_what_really_came_back_is_counted()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var elsewhere = Directory.CreateTempSubdirectory("DeveMediaManagerElsewhere").FullName;
        try
        {
            Create(app, "a.mkv");
            Create(app, "b.mkv");
            Link($"{elsewhere}/c.mkv", Create(app, "c.mkv"));
            Link($"{app.MediaDirectory}/a-second-name.mkv", $"{app.MediaDirectory}/a.mkv");
            Link($"{app.MediaDirectory}/a-third-name.mkv", $"{app.MediaDirectory}/a.mkv");
            var set = (await CheckAsync(app, client)).Single();
            Assert.AreEqual((3, (long)Size), (set.Copies, set.FreesBytes));
            var activity = await LinkAsync(app, client, set.Id);
            Assert.AreEqual((ActivityStatus.Succeeded, (long)Size), (activity.Status, activity.BytesFreed), "the third copy still has a name somewhere else");
        }
        finally
        {
            Directory.Delete(elsewhere, true);
        }
    }

    [TestMethod]
    public async Task Names_outside_the_media_folder_are_counted_honestly()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var elsewhere = Directory.CreateTempSubdirectory("DeveMediaManagerElsewhere").FullName;
        try
        {
            foreach (var name in new[] { "a.mkv", "b.mkv" }) Link($"{elsewhere}/{name}", Create(app, name));
            var set = (await CheckAsync(app, client)).Single();
            Assert.AreEqual((DuplicateState.Impossible, 0L), (set.State, set.FreesBytes));
            StringAssert.StartsWith(set.Explanation, "These files are also hardlinked outside the media folder");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/duplicates/link", new[] { set.Id })).StatusCode);
        }
        finally
        {
            Directory.Delete(elsewhere, true);
        }
    }

    [TestMethod]
    public async Task It_looks_by_itself_at_the_chosen_hour_and_links_when_it_is_automatic()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var one = Create(app, "a.mkv");
        var other = Create(app, "b.mkv");
        var now = app.Clock.GetUtcNow();
        app.Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var night = new DateTimeOffset(now.Year, now.Month, now.Day, 4, 0, 30, TimeSpan.Zero).AddDays(1);
        app.Clock.SetUtcNow(night.AddHours(-1));
        await Task.Delay(300);
        Assert.AreEqual(0, (await app.FinishJobsAsync()).Count(a => a.Kind == ActivityKind.Duplicates), "it is not four o'clock yet");
        app.Clock.SetUtcNow(night);
        await TestApp.WaitUntilAsync(async () => (await app.ActivityTitlesAsync()).Contains("Look for duplicates"), "it looks at four o'clock");
        var check = (await app.FinishJobsAsync()).Single(a => a.Kind == ActivityKind.Duplicates);
        Assert.AreEqual(("Runs every 7 days at 04:00", "Schedule"), (check.Reason, check.TriggeredBy));
        Assert.AreNotEqual(IdOf(one), IdOf(other), "it is still Manual");
        app.Clock.SetUtcNow(night.AddMinutes(5));
        await Task.Delay(300);
        app.Clock.SetUtcNow(night.AddDays(1));
        await Task.Delay(300);
        Assert.AreEqual(1, (await app.FinishJobsAsync()).Count(a => a.Kind == ActivityKind.Duplicates), "once every seven days is enough");

        var seen = (await client.GetFromJsonAsync<DuplicateEndpoints.DuplicatesDto>("/api/duplicates", TestApp.Json))!.Sets.Select(s => s.Seen).ToArray();
        foreach (var (confirmed, because) in new[] { ((string[]?)null, "Review the list before you turn on Auto."), ([], "The list has changed: 1 item is new or different.") })
            StringAssert.Contains(await (await client.PutAsJsonAsync("/api/features/duplicates", new { enabled = true, mode = "Auto", confirmed })).Content.ReadAsStringAsync(), because);
        (await client.PutAsJsonAsync("/api/features/duplicates", new { enabled = true, mode = "Auto", confirmed = seen })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.AreEqual(IdOf(one), IdOf(other));
        Create(app, "c.mkv");
        app.Clock.SetUtcNow(night.AddDays(7));
        await TestApp.WaitUntilAsync(() => Task.FromResult(IdOf($"{app.MediaDirectory}/c.mkv") == IdOf(one)), "the new copy becomes a link as well");
        await app.FinishJobsAsync();
    }

    [TestMethod]
    public async Task Turned_off_it_does_nothing()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        Create(app, "a.mkv");
        Create(app, "b.mkv");
        (await client.PutAsJsonAsync("/api/features/duplicates", new { enabled = false })).EnsureSuccessStatusCode();
        var now = app.Clock.GetUtcNow();
        app.Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        app.Clock.SetUtcNow(new DateTimeOffset(now.Year, now.Month, now.Day, 4, 0, 30, TimeSpan.Zero).AddDays(1));
        await Task.Delay(500);
        Assert.AreEqual(0, (await app.FinishJobsAsync()).Count);
        foreach (var options in new object[] { new { hour = 24 }, new { everyDays = 0 }, new { minimumMegabytes = 0 } })
            Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/features/duplicates", new { enabled = true, options })).StatusCode);
    }
}
