using System.Net;
using System.Net.Http.Json;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Torrents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

/// <summary>Which torrents can go, and what must stay whatever happens.</summary>
[TestClass]
public class TorrentTests
{
    private const long Gigabyte = 1L << 30;

    private static async Task<(TestApp App, HttpClient Client)> StartAsync(bool withFiles = true, Action<FakeLibrary>? prepare = null)
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 40, series: 15);
        prepare?.Invoke(fakes);
        var app = await TestApp.StartAsync(fakes, withFiles);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "qbittorrent");
        await app.SyncAsync();
        return (app, client);
    }

    private static Task<List<TorrentRecord>> RecordsAsync(TestApp app) => app.QueryAsync(db => db.Torrents.AsNoTracking().OrderBy(t => t.Name).ThenBy(t => t.Hash).ToListAsync());

    private static async Task SaveRuleAsync(TestApp app, HttpClient client, string tracker, double days, double? ratio = null, string mode = "Manual", IEnumerable<TorrentRecord>? confirmed = null, HttpStatusCode expected = HttpStatusCode.NoContent, string? because = null)
    {
        var answer = await client.PutAsJsonAsync("/api/torrents/rules", new { tracker, mode, minimumDays = days, minimumRatio = ratio, confirmed = confirmed?.Select(TorrentJudge.SeenOf) });
        var body = await answer.Content.ReadAsStringAsync();
        Assert.AreEqual(expected, answer.StatusCode, body);
        if (because is not null) StringAssert.Contains(body, because);
        await app.FinishJobsAsync();
    }

    private static string Describe(IEnumerable<TorrentRecord> records) => string.Join("\n", records.Select(r => $"{r.Name} {r.Tracker} {r.Use} go={r.CanGo} frees={r.FreesBytes}: {r.Explanation}"));

    [TestMethod]
    public async Task It_knows_for_each_torrent_what_still_uses_it()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var records = await RecordsAsync(app);
        Assert.AreEqual(app.Fakes.Torrents.Count, records.Count);
        foreach (var torrent in app.Fakes.Torrents)
        {
            var record = records.Single(r => r.Hash == torrent.Hash);
            var videos = torrent.Files.Where(f => f.Path.EndsWith(".mkv")).ToList();
            var linked = videos.Count(f => f is { LibraryPath: not null, IsCopied: false });
            var isImported = app.Fakes.Imports.Any(i => i.DownloadId.Equals(torrent.Hash, StringComparison.OrdinalIgnoreCase));
            var expected = torrent.Progress < 1 ? TorrentUse.Downloading : linked == videos.Count ? TorrentUse.InUse : linked > 0 ? TorrentUse.PartlyInUse : isImported ? TorrentUse.NoLongerNeeded : TorrentUse.NeverImported;
            Assert.AreEqual(expected, record.Use, Describe([record]));
            Assert.IsFalse(record.CanGo, "no tracker has a rule yet");
        }

        foreach (var use in new[] { TorrentUse.Downloading, TorrentUse.InUse, TorrentUse.PartlyInUse, TorrentUse.NoLongerNeeded, TorrentUse.NeverImported }) Assert.IsTrue(records.Any(r => r.Use == use), $"nothing tests {use}");

        var used = records.First(r => r.Use == TorrentUse.InUse && r.MediaItemId is not null);
        var title = await app.QueryAsync(db => db.MediaItems.Where(m => m.Id == used.MediaItemId).Select(m => m.Title).SingleAsync());
        StringAssert.Contains(used.Explanation, title);
        Assert.IsTrue(used.Files.Any(f => f.UsedAt is not null && f.UsedAt.StartsWith(app.MediaDirectory + "/library/")), "it says where in the library each file is used");
        Assert.AreEqual(0, used.FreesBytes);

        var partly = records.First(r => r.Use == TorrentUse.PartlyInUse);
        Assert.AreEqual(partly.Files.Where(f => f.UsedAt is null).Sum(f => f.SizeBytes), partly.FreesBytes, "only what nothing uses comes back");
    }

    [TestMethod]
    public async Task Without_the_media_folder_nothing_can_go()
    {
        var (app, client) = await StartAsync(withFiles: false);
        await using var disposing = app;
        foreach (var tracker in app.Fakes.Torrents.Select(t => t.Tracker).Distinct()) await SaveRuleAsync(app, client, tracker, 0);
        await app.SyncAsync();
        var records = await RecordsAsync(app);
        Assert.AreEqual(app.Fakes.Torrents.Count, records.Count);
        Assert.IsTrue(records.All(r => r is { CanGo: false, Use: TorrentUse.Unknown or TorrentUse.Downloading }), Describe(records));
    }

    [TestMethod]
    public async Task A_rule_only_counts_for_its_own_tracker()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 14, 2);
        var records = await RecordsAsync(app);
        Assert.IsTrue(records.Where(r => r.Tracker != "tracker.alpha.example").All(r => !r.CanGo), Describe(records));
        foreach (var record in records.Where(r => r.Tracker == "tracker.alpha.example"))
        {
            var isMet = record.SeedingSeconds >= 14 * 86400 || record.Ratio >= 2;
            var isUseless = record.Use == TorrentUse.NoLongerNeeded || (record.Use == TorrentUse.PartlyInUse && record.FreesBytes >= 5 * Gigabyte);
            Assert.AreEqual(isMet && isUseless, record.CanGo, Describe([record]));
        }

        Assert.IsTrue(records.Any(r => r.CanGo));
        Assert.AreEqual(0, app.Fakes.Changes.Count, "it is Manual");
    }

    [TestMethod]
    public async Task A_torrent_that_is_too_young_waits_until_its_time_has_come()
    {
        var name = "";
        var (app, client) = await StartAsync(prepare: fakes =>
        {
            var torrent = fakes.Torrents.First(t => t.Progress >= 1 && t.State == "stalledUP" && t.Files.All(f => f.LibraryPath is null) && fakes.Imports.Any(i => i.SourceTitle == t.Name));
            name = torrent.Name;
            fakes.Torrents[fakes.Torrents.IndexOf(torrent)] = torrent with { Tracker = "tracker.young.example", AddedAt = DateTime.UtcNow.AddDays(-3).AddHours(-2), Ratio = 0.5 };
        });
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.young.example", 10, 1);
        var record = (await RecordsAsync(app)).Single(r => r.Name == name);
        Assert.IsFalse(record.CanGo, Describe([record]));
        Assert.AreEqual(7, (record.CanGoAt!.Value - DateTime.UtcNow).TotalDays, 0.1);
        StringAssert.Contains(record.Explanation, "so it can't be removed yet.");
        await SaveRuleAsync(app, client, "tracker.young.example", 10, 0.5);
        Assert.IsTrue((await RecordsAsync(app)).Single(r => r.Name == name).CanGo, "the ratio is enough as well");
        await SaveRuleAsync(app, client, "tracker.young.example", 3);
        Assert.IsTrue((await RecordsAsync(app)).Single(r => r.Name == name).CanGo, "and so is the time");
        await SaveRuleAsync(app, client, "tracker.young.example", 3.2);
        Assert.IsFalse((await RecordsAsync(app)).Single(r => r.Name == name).CanGo);
    }

    [TestMethod]
    public async Task Automatic_removes_what_can_go_and_nothing_in_the_library_changes()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        const string tracker = "tracker.alpha.example";
        await SaveRuleAsync(app, client, tracker, 0, mode: "Auto", confirmed: [], expected: HttpStatusCode.BadRequest, because: "Save the rule and review");
        await SaveRuleAsync(app, client, tracker, 0);
        var ready = (await RecordsAsync(app)).Where(r => r.CanGo).ToList();
        Assert.IsTrue(ready.Any(r => r.Use == TorrentUse.PartlyInUse) && ready.Any(r => r.Use == TorrentUse.NoLongerNeeded), Describe(ready));
        var library = Directory.EnumerateFiles($"{app.MediaDirectory}/library", "*", SearchOption.AllDirectories).Order().ToList();
        await SaveRuleAsync(app, client, tracker, 0, mode: "Auto", expected: HttpStatusCode.BadRequest, because: "Review the list before you turn on Auto.");
        await SaveRuleAsync(app, client, tracker, 0, mode: "Auto", confirmed: ready.Skip(1), expected: HttpStatusCode.BadRequest, because: "The list has changed: 1 torrent is new or different.");

        var last = await app.LastActivityAsync();
        await SaveRuleAsync(app, client, tracker, 0, mode: "Auto", confirmed: ready);
        var removed = (await app.FinishJobsAsync(last)).Where(a => a.Title.StartsWith("Remove the torrent")).ToList();
        CollectionAssert.AreEquivalent(ready.Select(r => $"Remove the torrent {r.Name}").ToList(), removed.Select(a => a.Title).ToList());
        foreach (var activity in removed)
        {
            var record = ready.First(r => activity.Title.EndsWith(r.Name));
            Assert.AreEqual((ActivityStatus.Succeeded, ActivityKind.Torrents, record.Explanation, record.FreesBytes), (activity.Status, activity.Kind, activity.Reason, activity.BytesFreed), activity.Summary);
            Assert.IsTrue(record.Files.All(f => activity.Steps.Any(s => s.Path == f.Path && s.Bytes == f.SizeBytes)), "every file is in the history with its size");
        }

        Assert.IsTrue(ready.All(r => app.Fakes.Torrents.All(t => t.Hash != r.Hash)));
        Assert.IsTrue(ready.Where(r => !r.SharesFiles).SelectMany(r => r.Files).All(f => !File.Exists(f.Path)));
        CollectionAssert.AreEqual(library, Directory.EnumerateFiles($"{app.MediaDirectory}/library", "*", SearchOption.AllDirectories).Order().ToList());
        Assert.IsTrue((await RecordsAsync(app)).All(r => r.Tracker != tracker || !r.CanGo));
        await app.ChangeAsync(db => db.TrackerRules.ExecuteUpdateAsync(set => set.SetProperty(r => r.Auto.Confirmed, 100)));
        (await client.PostAsync("/api/torrents/check", null)).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.AreEqual(0, await app.QueryAsync(db => db.TrackerRules.Select(r => r.Auto.Confirmed).SingleAsync()), "what someone removed by hand doesn't make room for others");
    }

    [TestMethod]
    public async Task It_waits_for_a_client_that_takes_minutes_to_delete_the_files()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var records = (await RecordsAsync(app)).Where(r => r.Use == TorrentUse.NoLongerNeeded && !r.SharesFiles).OrderByDescending(r => r.Files.Count).Take(2).ToList();
        var stillThere = new List<string>();
        app.Fakes.OnDelete = async _ =>
        {
            app.Clock.Advance(TimeSpan.FromSeconds(100)); // In total far longer than it waits for one file.
            await Task.Delay(300);
        };
        app.Fakes.OnRequest = request =>
        {
            if (request.StartsWith("POST") && request.EndsWith("/torrents/delete")) stillThere.AddRange(records.Where(r => app.Fakes.Torrents.All(t => t.Hash != r.Hash)).SelectMany(r => r.Files).Select(f => f.Path).Where(File.Exists));
        };
        (await client.PostAsJsonAsync("/api/torrents/remove", records.Select(TestApp.Chosen))).EnsureSuccessStatusCode();
        var activities = (await app.FinishJobsAsync()).Where(a => a.Title.StartsWith("Remove the torrent")).ToList();
        Assert.AreEqual(2, activities.Count);
        foreach (var (record, activity) in records.Zip(activities))
        {
            Assert.AreEqual((ActivityStatus.Succeeded, record.FreesBytes), (activity.Status, activity.BytesFreed), activity.Summary);
            StringAssert.StartsWith(activity.Summary, "Removed from qbittorrent, which freed ");
            Assert.IsTrue(record.Files.All(f => !File.Exists(f.Path)));
        }

        Assert.IsTrue(records[0].Files.Count > 10 && activities[0].Steps.Any(s => s.Message == $"qbittorrent deleted all {records[0].Files.Count} files"), string.Join('\n', activities[0].Steps.Select(s => s.Message)));
        Assert.AreEqual(0, stillThere.Count, "the next torrent only goes when the files of the one before it are gone");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    public async Task Files_that_the_client_can_not_delete_are_not_counted_as_free(int deletes)
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var records = (await RecordsAsync(app)).Where(r => r.Use == TorrentUse.NoLongerNeeded && !r.SharesFiles).OrderByDescending(r => r.Files.Count).Take(2).ToList();
        var asked = 0;
        app.Fakes.OnDelete = async _ =>
        {
            if (asked++ != deletes) return;
            await Task.Delay(1000); // So what went before is noticed first.
            app.Clock.Advance(TimeSpan.FromMinutes(3));
            throw new UnauthorizedAccessException();
        };
        (await client.PostAsJsonAsync("/api/torrents/remove", records.Select(TestApp.Chosen))).EnsureSuccessStatusCode();
        var activities = await app.FinishJobsAsync();
        var first = activities.First(a => a.Title.StartsWith("Remove the torrent"));
        var left = records[0].Files.Where(f => File.Exists(f.Path)).ToList();
        Assert.AreEqual(records[0].Files.Count - deletes, left.Count);
        CollectionAssert.AreEquivalent(left.Select(f => (f.Path, f.SizeBytes)).ToList(), first.Steps.Where(s => s.Message == "qbittorrent didn't delete this file").Select(s => (s.Path!, s.Bytes!.Value)).ToList());
        Assert.IsTrue((await RecordsAsync(app)).All(r => r.Hash != records[0].Hash), "the client doesn't have it anymore");
        if (deletes == 0)
        {
            Assert.AreEqual((ActivityStatus.Failed, 0L), (first.Status, first.BytesFreed), first.Summary);
            StringAssert.Contains(first.Summary, "Check that qbittorrent has permission to delete them.");
            Assert.IsTrue(activities.Any(a => a.Title == "Cancel 1 other job") && app.Fakes.Torrents.Any(t => t.Hash == records[1].Hash), "the same would happen with the next one");
        }
        else
        {
            Assert.AreEqual((ActivityStatus.Warning, records[0].Files.Except(left).Sum(f => f.SizeBytes)), (first.Status, first.BytesFreed), first.Summary);
            StringAssert.Contains(first.Summary, $"qbittorrent didn't delete {left.Count} files.");
            Assert.IsTrue(app.Fakes.Torrents.All(t => t.Hash != records[1].Hash));
        }
    }

    [TestMethod]
    public async Task Files_that_another_torrent_has_as_well_stay()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var record = (await RecordsAsync(app)).Single(r => r.Tracker == "announce.delta.example");
        Assert.IsTrue(record.SharesFiles);
        StringAssert.Contains(record.Explanation, "Another torrent uses the same files");
        Assert.AreEqual(0, record.FreesBytes);
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(record) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the torrent"));
        Assert.AreEqual((ActivityStatus.Succeeded, 0L, "demo"), (activity.Status, activity.BytesFreed, activity.TriggeredBy));
        Assert.IsTrue(record.Files.All(f => File.Exists(f.Path)));
        Assert.IsTrue(app.Fakes.Torrents.All(t => t.Hash != record.Hash) && app.Fakes.Torrents.Any(t => t.Name == record.Name));

        // With the other one gone, the last one takes the files with it.
        await app.SyncAsync();
        var other = (await RecordsAsync(app)).Single(r => r.Name == record.Name);
        Assert.IsFalse(other.SharesFiles);
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(other) })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsTrue(record.Files.All(f => !File.Exists(f.Path)));
    }

    [TestMethod]
    public async Task What_the_library_started_to_use_since_the_check_stays()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        var record = (await RecordsAsync(app)).First(r => r is { CanGo: true, Use: TorrentUse.NoLongerNeeded, SharesFiles: false });
        var file = record.Files.MaxBy(f => f.SizeBytes)!;
        File.CreateHardLink($"{app.MediaDirectory}/library/movies/just imported.mkv", file.Path);
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(record) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the torrent"));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "has changed since you selected it");
        Assert.AreEqual(0, app.Fakes.Changes.Count);
        Assert.IsTrue(File.Exists(file.Path));
    }

    [TestMethod]
    public async Task A_library_that_plays_straight_from_the_downloads_keeps_its_files()
    {
        // Without hard links someone can point Radarr at the folder of the torrents itself.
        FakeTorrent? direct = null;
        var (app, client) = await StartAsync(prepare: fakes =>
        {
            var title = fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true });
            fakes.Torrents.Add(direct = new FakeTorrent("straight", "/media", "radarr", "tracker.alpha.example", title.SizeBytes, 1, "stalledUP", DateTime.UtcNow.AddYears(-1), 50) { Files = [new(title.MovieFile["/media/".Length..], title.SizeBytes)] });
        });
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        var record = (await RecordsAsync(app)).Single(r => r.Hash == direct!.Hash);
        Assert.AreEqual((TorrentUse.InUse, false), (record.Use, record.CanGo), Describe([record]));
        StringAssert.Contains(record.Explanation, "directly from the torrent's folder (not hardlinked)");
        var refused = await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(record) });
        Assert.AreEqual(HttpStatusCode.BadRequest, refused.StatusCode);

        // And also when it was waiting already.
        await app.Services.GetRequiredService<Jobs.JobQueue>().AddAsync([Jobs.JobQueue.Create(JobKind.RemoveTorrent, new TorrentRemover.Payload(record.ServiceConnectionId, record.Hash, record.Name, null, TorrentJudge.SeenOf(record)), "Remove it", "Test", "test", "test")], CancellationToken.None);
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title == "Remove it");
        Assert.AreEqual((ActivityStatus.Failed, "Not removed: your library uses these files directly from the torrent's folder (not hardlinked), so they would be deleted from your library too."), (activity.Status, activity.Summary));
        Assert.IsTrue(File.Exists(app.Fakes.ToLocal(app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true }).MovieFile)));
    }

    [TestMethod]
    [DataRow("qbittorrent", FakeFault.Down)]
    [DataRow("qbittorrent", FakeFault.Empty)]
    [DataRow("qbittorrent", FakeFault.Odd)]
    [DataRow("qbittorrent", FakeFault.Dropped)]
    [DataRow("radarr", FakeFault.Down)]
    [DataRow("sonarr", FakeFault.Empty)]
    public async Task When_a_service_has_a_problem_nothing_can_go_by_mistake(string service, FakeFault fault)
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        foreach (var tracker in app.Fakes.Torrents.Select(t => t.Tracker).Distinct()) await SaveRuleAsync(app, client, tracker, 0);
        var before = await RecordsAsync(app);
        app.Fakes.Faults[service] = fault;
        var activity = await app.SyncAsync();
        Assert.IsTrue(activity.Status is ActivityStatus.Warning or ActivityStatus.Failed, activity.Status.ToString());
        var after = await RecordsAsync(app);
        CollectionAssert.AreEqual(before.Select(r => r.Hash).ToList(), after.Select(r => r.Hash).ToList(), "what was known stays");
        Assert.IsTrue(after.All(r => !r.CanGo || before.Single(b => b.Hash == r.Hash).CanGo), "nothing may go because of it");
    }

    [TestMethod]
    public async Task A_library_that_disappears_from_the_disk_does_not_make_every_torrent_useless()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        foreach (var tracker in app.Fakes.Torrents.Select(t => t.Tracker).Distinct()) await SaveRuleAsync(app, client, tracker, 0);
        // As if the folder of the library is no longer mounted: the links of the torrents have one name less, but the count stays.
        var elsewhere = Directory.CreateTempSubdirectory("DeveMediaManagerElsewhere").FullName;
        Directory.Move($"{app.MediaDirectory}/library", $"{elsewhere}/library");
        try
        {
            await app.SyncAsync();
            var records = await RecordsAsync(app);
            Assert.IsTrue(records.All(r => !r.CanGo), Describe(records.Where(r => r.CanGo)));
            Assert.IsTrue(records.Any(r => r.Explanation.Contains("DeveMediaManager can't tell which downloads are still in use.")));
        }
        finally
        {
            Directory.Delete(elsewhere, true);
        }
    }

    [TestMethod]
    public async Task A_torrent_of_which_the_files_are_nowhere_is_not_judged()
    {
        FakeTorrent? torrent = null;
        var (app, client) = await StartAsync(prepare: fakes => torrent = fakes.Torrents.First(t => t.Progress >= 1 && t.Files.Count(f => f.LibraryPath is not null) == 0 && fakes.Imports.Any(i => i.SourceTitle == t.Name)));
        await using var disposing = app;
        await SaveRuleAsync(app, client, torrent!.Tracker, 0);
        Assert.IsTrue((await RecordsAsync(app)).Where(r => r.Hash == torrent.Hash).All(r => r is { Use: TorrentUse.NoLongerNeeded, CanGo: true }));

        // As if someone moved it by hand. What it is used for there isn't known.
        foreach (var file in torrent.Files) File.Move(app.Fakes.ToLocal($"{torrent.Folder}/{file.Path}"), $"{app.MediaDirectory}/{Path.GetFileName(file.Path)}");
        await app.SyncAsync();
        var record = (await RecordsAsync(app)).First(r => r.Hash == torrent.Hash);
        Assert.AreEqual((TorrentUse.Unknown, false), (record.Use, record.CanGo), Describe([record]));
        StringAssert.Contains(record.Explanation, "Its files were not found in the media folder");
    }

    /// <summary>A torrent with three movies: one in the library, one that was there once, and one that Radarr never took over.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task What_was_never_imported_of_a_torrent_may_be_the_only_copy(bool isPartlyInUse)
    {
        const string tracker = "tracker.packs.example";
        var (app, client) = await StartAsync(prepare: fakes =>
        {
            var title = fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true });
            FakeTorrent Pack(string name, params FakeTorrentFile[] files) => new(name, "/downloads/movies", "radarr", tracker, files.Sum(f => f.SizeBytes), 1, "stalledUP", DateTime.UtcNow.AddDays(-90), 3) { Files = files };
            FakeTorrentFile[] known = [.. isPartlyInUse ? [new FakeTorrentFile("Pack/In.Use.mkv", title.SizeBytes, title.MovieFile)] : Array.Empty<FakeTorrentFile>(), new("Pack/Was.Here.mkv", 8 * Gigabyte)];
            var pack = Pack("Pack", [.. known, new("Pack/Only.Here.mkv", 9 * Gigabyte), new("Pack/Only.Here.nfo", 100)]);
            // The same, but what never got in is not a movie.
            var extras = Pack("Extras", [.. known.Select(f => f with { Path = f.Path.Replace("Pack/", "Extras/") }), new("Extras/Featurettes/Making Of.mkv", 7 * Gigabyte), new("Extras/Was.Here-trailer.mkv", Gigabyte)]);
            fakes.Torrents.AddRange([pack, extras]);
            foreach (var torrent in new[] { pack, extras })
                foreach (var file in new[] { "In.Use.mkv", "Was.Here.mkv" }) fakes.Imports.Add(new FakeImport(7000 + fakes.Imports.Count, true, title.Id, torrent.Hash.ToUpperInvariant(), torrent.Name, $"/downloads/movies/{torrent.Name}/{file}", DateTime.UtcNow.AddDays(-89)));
        });
        await using var disposing = app;
        await SaveRuleAsync(app, client, tracker, 0);
        var records = await RecordsAsync(app);
        var pack = records.Single(r => r.Name == "Pack");
        Assert.AreEqual((isPartlyInUse ? TorrentUse.PartlyInUse : TorrentUse.NeverImported, false, true), (pack.Use, pack.CanGo, pack.MayBeOnlyCopy), Describe([pack]));
        StringAssert.Contains(pack.Explanation, "Only.Here.mkv was");
        var extras = records.Single(r => r.Name == "Extras");
        Assert.AreEqual((isPartlyInUse ? TorrentUse.PartlyInUse : TorrentUse.NoLongerNeeded, true, false), (extras.Use, extras.CanGo, extras.MayBeOnlyCopy), Describe([extras]));
        var torrents = await client.GetFromJsonAsync<TorrentEndpoints.TorrentsDto>("/api/torrents", TestApp.Json);
        Assert.IsTrue(torrents!.Torrents.Single(t => t.Name == "Pack").MayBeOnlyCopy, "the page warns about it");
    }

    [TestMethod]
    public async Task Two_torrents_with_the_same_files_leave_nothing_behind()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        var shared = (await RecordsAsync(app)).Where(r => r.SharesFiles).ToList();
        Assert.AreEqual(2, shared.Count);
        (await client.PostAsJsonAsync("/api/torrents/remove", shared.Select(r => TestApp.Chosen(r)))).EnsureSuccessStatusCode();
        var activities = (await app.FinishJobsAsync()).Where(a => a.Title.StartsWith("Remove the torrent")).ToList();
        CollectionAssert.AreEqual(new[] { 0L, shared[0].SizeBytes }, activities.Select(a => a.BytesFreed).ToList(), string.Join("\n", activities.Select(a => a.Summary)));
        Assert.IsFalse(activities[1].Summary!.Contains("Another torrent"), activities[1].Summary);
        Assert.IsTrue(shared.SelectMany(r => r.Files).All(f => !File.Exists(f.Path)));
    }

    /// <summary>Without hard links there are people who let the library point to the downloads.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_symbolic_link_in_the_library_keeps_a_torrent(bool isPathOfAnotherContainer)
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        var ready = (await RecordsAsync(app)).First(r => r is { CanGo: true, Use: TorrentUse.NoLongerNeeded, SharesFiles: false });
        var file = ready.Files.MaxBy(f => f.SizeBytes)!.Path;
        var title = app.Fakes.Titles.First(t => t is { IsMovie: true, IsManaged: true });
        File.CreateSymbolicLink($"{app.Fakes.ToLocal(title.Folder)}/linked.mkv", isPathOfAnotherContainer ? file.Replace($"{app.MediaDirectory}/torrents", "/downloads") : file);

        // The last check is from before the link was made, and only a moment ago.
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(ready) })).EnsureSuccessStatusCode();
        StringAssert.Contains((await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the torrent")).Summary, "linked.mkv is a symbolic link to it");
        Assert.IsTrue(File.Exists(file), "it was removed while the library uses it");

        await app.SyncAsync();
        var record = (await RecordsAsync(app)).Single(r => r.Hash == ready.Hash);
        Assert.AreEqual((TorrentUse.InUse, false), (record.Use, record.CanGo), Describe([record]));
        StringAssert.Contains(record.Explanation, title.Title);
        StringAssert.Contains(record.Explanation, "directly from the torrent's folder (not hardlinked)");
    }

    [TestMethod]
    public async Task A_second_folder_of_the_library_that_is_not_here_stops_everything()
    {
        // Half of the movies is on another disk, and only the first one is mounted in this container.
        await using var app = await TestApp.StartAsync(withFiles: true);
        var client = await app.LoginAsync();
        var elsewhere = app.Fakes.Titles.Where((t, i) => t is { IsMovie: true, IsManaged: true } && i % 2 == 0).ToHashSet();
        foreach (var title in elsewhere) Directory.Delete(app.Fakes.ToLocal(title.Folder), true);
        app.Fakes.Titles = app.Fakes.Titles.Select(t => elsewhere.Contains(t) ? t with { Root = "/media2/movies" } : t).ToList();
        await app.AddServicesAsync("radarr", "sonarr", "plex", "qbittorrent");
        await app.SyncAsync();
        foreach (var tracker in app.Fakes.Torrents.Select(t => t.Tracker).Distinct()) await SaveRuleAsync(app, client, tracker, 0);
        var records = await RecordsAsync(app);
        Assert.IsTrue(records.All(r => !r.CanGo), Describe(records.Where(r => r.CanGo)));
        Assert.IsTrue(records.Any(r => r.Explanation.Contains("radarr in /media2/movies")), Describe(records));
        Assert.IsTrue(records.Any(r => r.Use == TorrentUse.InUse), "what is certainly used is still known");
    }

    [TestMethod]
    public async Task It_says_so_when_the_library_has_a_copy_of_its_own()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var copied = app.Fakes.Torrents.Single(t => t.Files.Any(f => f.IsCopied));
        var record = (await RecordsAsync(app)).Single(r => r.Hash == copied.Hash);
        StringAssert.Contains(record.Explanation, "has its own copy of these files");
        Assert.AreEqual(1, (await RecordsAsync(app)).Count(r => r.Explanation.Contains("its own copy")), "and only then");
    }

    [TestMethod]
    public async Task A_better_version_of_the_same_size_is_not_a_copy()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var records = await RecordsAsync(app);
        var corrected = app.Fakes.Imports.Where(i => i.SourceTitle.EndsWith(".REPACK")).ToList();
        Assert.IsNotEmpty(corrected, "nothing tests this");
        foreach (var import in corrected)
        {
            var torrent = app.Fakes.Torrents.First(t => t.Name == import.SourceTitle[..^".REPACK".Length]); // Another tracker can have it as well.
            Assert.AreEqual(app.Fakes.Titles.Single(t => t.IsMovie && t.Id == import.TitleId).SizeBytes, torrent.Files[0].SizeBytes, "exactly as big");
            var record = records.Single(r => r.Hash == torrent.Hash);
            Assert.AreEqual(TorrentUse.NoLongerNeeded, record.Use, Describe([record]));
            StringAssert.StartsWith(record.Explanation, $"Replaced by {import.SourceTitle} on {import.At.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}. Your library no longer uses these files.");
        }
    }

    [TestMethod]
    [DataRow("same", "Replaced by New.S01 on 3 Feb 2026.")]
    [DataRow("separate", "Replaced by other downloads, most recently by New.S01E02 on 4 Feb 2026.")]
    [DataRow("at the same moment", "Replaced by New.S01 on 3 Feb 2026.")]
    [DataRow("half", "It was imported, but your library no longer uses these files.")]
    [DataRow("back again", "It was imported, but your library no longer uses these files.")]
    [DataRow("installed again", "It was imported, but your library no longer uses these files.")]
    [DataRow("not known", "It was imported, but your library no longer uses these files.")]
    public async Task It_only_says_what_replaced_a_torrent_when_that_is_all_of_it(string what, string expected)
    {
        var torrent = new FakeTorrent("Old.S01", "/downloads/tv", "sonarr", "tracker.old.example", 2 * Gigabyte, 1, "stalledUP", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 3) { Files = [new("Old.S01/Old.S01E01.mkv", Gigabyte), new("Old.S01/Old.S01E02.mkv", Gigabyte)] };
        var (app, _) = await StartAsync(prepare: fakes =>
        {
            fakes.Torrents.Add(torrent);
            void Import(long id, string source, int episode, int month, int day, string? hash = null, int title = 9_999) =>
                fakes.Imports.Add(new FakeImport(id, false, title, hash ?? $"{source}-{episode}", source, $"/downloads/tv/{source}/{torrent.Files[episode - 1].Path.Split('/')[1]}", new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Utc)));
            fakes.Imports.RemoveAll(i => !i.IsMovie); // Their numbers don't go with these dates.
            foreach (var episode in new[] { 1, 2 }) Import(8_000 + episode, torrent.Name, episode, 1, 2, torrent.Hash.ToUpperInvariant());
            if (what != "not known") Import(what == "installed again" ? 1 : 8_010, what == "separate" ? "New.S01E01" : "New.S01", 1, 2, 3);
            if (what is not ("not known" or "half")) Import(what == "installed again" ? 2 : 8_011, what == "separate" ? "New.S01E02" : "New.S01", 2, 2, what == "separate" ? 4 : 3);
            if (what == "at the same moment") Import(8_000, "Something.Else.S01E01", 1, 1, 3, "SOMETHING-ELSE", title: 9_998);
            if (what == "back again") Import(8_012, torrent.Name, 2, 2, 5, torrent.Hash.ToUpperInvariant());
        });
        await using var disposing = app;
        var record = (await RecordsAsync(app)).Single(r => r.Hash == torrent.Hash);
        Assert.AreEqual(TorrentUse.NoLongerNeeded, record.Use, Describe([record]));
        StringAssert.StartsWith(record.Explanation, expected);
    }

    [TestMethod]
    public async Task While_Radarr_is_away_it_is_not_known_what_still_has_to_be_imported()
    {
        FakeTorrent? torrent = null;
        var (app, client) = await StartAsync(prepare: fakes => torrent = fakes.Torrents.First(t => t.Progress >= 1 && t.Category == "radarr" && t.Files.All(f => f.LibraryPath is null) && fakes.Imports.Any(i => i.SourceTitle == t.Name)));
        await using var disposing = app;
        await SaveRuleAsync(app, client, torrent!.Tracker, 0);
        var before = (await RecordsAsync(app)).First(r => r.Hash == torrent.Hash);
        Assert.AreEqual((TorrentUse.NoLongerNeeded, true), (before.Use, before.CanGo), Describe([before]));

        app.Fakes.Faults["radarr"] = FakeFault.Down;
        await app.SyncAsync();
        var during = (await RecordsAsync(app)).First(r => r.Hash == torrent.Hash);
        Assert.AreEqual((TorrentUse.Unknown, false), (during.Use, during.CanGo), Describe([during]));
        StringAssert.Contains(during.Explanation, "Unable to check whether it still has to be imported.");

        // It was asked for again, and Radarr waits for this very torrent.
        app.Fakes.Faults.Clear();
        app.Fakes.Queue.Add(new FakeQueued(77, true, torrent.Hash.ToUpperInvariant(), torrent.Name, $"{torrent.Folder}/{torrent.Name}", null));
        await app.SyncAsync();
        var after = (await RecordsAsync(app)).First(r => r.Hash == torrent.Hash);
        Assert.AreEqual((TorrentUse.WaitingForImport, false), (after.Use, after.CanGo), Describe([after]));
    }

    [TestMethod]
    public async Task A_Radarr_that_was_installed_again_counts_from_one_again()
    {
        FakeTorrent? torrent = null;
        var (app, client) = await StartAsync(prepare: fakes => torrent = fakes.Torrents.First(t => t.Progress >= 1 && t.Category == "radarr" && t.Files.All(f => f.LibraryPath is null) && fakes.Imports.All(i => i.SourceTitle != t.Name)));
        await using var disposing = app;
        await SaveRuleAsync(app, client, torrent!.Tracker, 0);
        Assert.AreEqual(TorrentUse.NeverImported, (await RecordsAsync(app)).Single(r => r.Hash == torrent.Hash).Use);
        var known = await app.QueryAsync(db => db.ImportRecords.CountAsync());
        var number = app.Fakes.Imports.First(i => i.IsMovie).Id;
        app.Fakes.Imports.RemoveAll(i => i.IsMovie);
        app.Fakes.Imports.Add(new FakeImport(number, true, 1, torrent.Hash.ToUpperInvariant(), torrent.Name, $"{torrent.Folder}/{torrent.Files[0].Path}", DateTime.UtcNow.AddHours(-2)));
        await app.SyncAsync();
        Assert.AreEqual(known + 1, await app.QueryAsync(db => db.ImportRecords.CountAsync()), "what was known stays, and the new one is not mistaken for an old one");
        Assert.AreEqual(TorrentUse.NoLongerNeeded, (await RecordsAsync(app)).Single(r => r.Hash == torrent.Hash).Use);
    }

    [TestMethod]
    public async Task A_client_that_renamed_a_file_is_asked_again()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var torrent = app.Fakes.Torrents.First(t => t.Progress >= 1 && t.Files.All(f => f.LibraryPath is null));
        var folder = $"{app.Fakes.ToLocal(torrent.Folder)}/{torrent.Name}";
        Directory.Move(folder, $"{app.Fakes.ToLocal(torrent.Folder)}/Another name");
        app.Fakes.Torrents[app.Fakes.Torrents.IndexOf(torrent)] = torrent with { Files = torrent.Files.Select(f => f with { Path = f.Path.Replace($"{torrent.Name}/", "Another name/") }).ToList() };
        await app.SyncAsync();
        var record = (await RecordsAsync(app)).First(r => r.Hash == torrent.Hash);
        Assert.IsTrue(record.Files.All(f => f.Path.Contains("/Another name/") && File.Exists(f.Path)), Describe([record]));
    }

    [TestMethod]
    public async Task Checking_without_anything_to_check_says_why()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        async Task<string> CheckAsync()
        {
            var last = await app.LastActivityAsync();
            (await client.PostAsync("/api/torrents/check", null)).EnsureSuccessStatusCode();
            return (await app.FinishJobsAsync(last)).Single().Summary!;
        }

        Assert.AreEqual("Skipped: no torrent client is connected.", await CheckAsync());
        await app.AddServicesAsync("qbittorrent");
        (await client.PutAsJsonAsync("/api/features/torrents", new { enabled = false })).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.AreEqual("Skipped: the Torrents page is turned off.", await CheckAsync());
    }

    [TestMethod]
    public async Task Suddenly_far_more_than_normal_pauses_the_rule()
    {
        var (app, client) = await StartAsync(prepare: fakes =>
        {
            for (var i = 0; i < 40; i++)
            {
                var torrent = new FakeTorrent($"Extra.{i}", "/downloads/movies", "radarr", "tracker.many.example", Gigabyte + i, 1, "stalledUP", DateTime.UtcNow.AddDays(-30), 1) { Files = [new($"Extra.{i}/Extra.{i}.mkv", Gigabyte + i)] };
                fakes.Torrents.Add(torrent);
            }
        });
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.many.example", 5);
        Assert.AreEqual(0, (await RecordsAsync(app)).Count(r => r.Tracker == "tracker.many.example" && r.CanGo), "they were never imported");
        await SaveRuleAsync(app, client, "tracker.many.example", 5, mode: "Auto", confirmed: []);
        await app.ChangeAsync(async db =>
        {
            var radarr = await db.ServiceConnections.SingleAsync(c => c.Type == "radarr");
            db.ImportRecords.AddRange(app.Fakes.Torrents.Where(t => t.Tracker == "tracker.many.example").Select((t, i) => new ImportRecord { ServiceConnectionId = radarr.Id, ExternalId = 900_000 + i, DownloadId = t.Hash, SourceTitle = t.Name, FileName = $"{t.Name}.mkv", ImportedAt = DateTime.UtcNow }));
        });
        var activity = await app.SyncAsync();
        await app.FinishJobsAsync();
        Assert.AreEqual(40, app.Fakes.Torrents.Count(t => t.Tracker == "tracker.many.example"));
        Assert.IsTrue(activity.Steps.Any(s => s.Level == ActivityLevel.Warning && s.Message.Contains("Paused the rule for")));
        StringAssert.Contains((await app.QueryAsync(db => db.TrackerRules.SingleAsync())).Auto.PausedBecause, "40 torrents can be removed at once");
    }

    [TestMethod]
    public async Task What_changed_in_the_client_since_the_check_stays()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        var record = (await RecordsAsync(app)).First(r => r is { CanGo: true, SharesFiles: false });
        var torrent = app.Fakes.Torrents.Single(t => t.Hash == record.Hash);
        app.Fakes.Torrents[app.Fakes.Torrents.IndexOf(torrent)] = torrent with { SizeBytes = torrent.SizeBytes + 1 };
        (await client.PostAsJsonAsync("/api/torrents/remove", new[] { TestApp.Chosen(record) })).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync()).Single(a => a.Title.StartsWith("Remove the torrent"));
        Assert.AreEqual(ActivityStatus.Failed, activity.Status);
        StringAssert.Contains(activity.Summary, "has changed since you selected it");
        Assert.IsTrue(record.Files.All(f => File.Exists(f.Path)) && app.Fakes.Torrents.Any(t => t.Hash == record.Hash));
    }

    [TestMethod]
    [DataRow("error")]
    [DataRow("missingFiles")]
    public async Task A_torrent_with_an_error_is_not_judged(string state)
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        var record = (await RecordsAsync(app)).First(r => r.CanGo);
        var index = app.Fakes.Torrents.FindIndex(t => t.Hash == record.Hash);
        app.Fakes.Torrents[index] = app.Fakes.Torrents[index] with { State = state };
        await client.PostAsync("/api/torrents/check", null);
        await app.FinishJobsAsync();
        record = (await RecordsAsync(app)).Single(r => r.Hash == record.Hash);
        Assert.AreEqual((TorrentUse.Unknown, false), (record.Use, record.CanGo), record.Explanation);
        StringAssert.Contains(record.Explanation, "reports an error or missing files");
    }

    [TestMethod]
    public async Task What_still_has_to_be_imported_of_a_torrent_keeps_all_of_it()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        foreach (var tracker in app.Fakes.Torrents.Select(t => t.Tracker).Distinct()) await SaveRuleAsync(app, client, tracker, 0);
        var record = (await RecordsAsync(app)).First(r => r is { Use: TorrentUse.PartlyInUse, CanGo: true });
        app.Fakes.Queue.Add(new FakeQueued(78, false, record.Hash.ToUpperInvariant(), record.Name, null!, null));
        await app.SyncAsync();
        var after = (await RecordsAsync(app)).Single(r => r.Hash == record.Hash);
        Assert.AreEqual((TorrentUse.WaitingForImport, false), (after.Use, after.CanGo), Describe([after]));
        StringAssert.Contains(after.Explanation, "The rest is waiting to be imported.");
    }

    [TestMethod]
    public async Task What_can_not_be_imported_says_why()
    {
        var (app, _) = await StartAsync();
        await using var disposing = app;
        var record = (await RecordsAsync(app)).First(r => r.Use == TorrentUse.NoLongerNeeded);
        app.Fakes.Queue.Add(new FakeQueued(78, true, record.Hash, record.Name, null!, "Not an upgrade for the file that is there"));
        await app.SyncAsync();
        var after = (await RecordsAsync(app)).Single(r => r.Hash == record.Hash);
        StringAssert.Contains(after.Explanation, "Unable to import automatically: Not an upgrade for the file that is there");
        Assert.IsFalse(after.CanGo);
    }

    [TestMethod]
    public async Task A_torrent_without_a_tracker_says_that_no_rule_is_about_it()
    {
        var (app, _) = await StartAsync(prepare: fakes =>
        {
            var torrent = fakes.Torrents.First(t => t.Progress >= 1 && t.Files.All(f => f.LibraryPath is null) && fakes.Imports.Any(i => i.SourceTitle == t.Name));
            fakes.Torrents.Add(torrent with { Name = "No.Tracker", Tracker = "", Hash = "00000000000000000000000000000000000000bb", Files = [new("No.Tracker/No.Tracker.mkv", Gigabyte)] });
            fakes.Imports.Add(new FakeImport(9001, true, 1, "00000000000000000000000000000000000000BB", "No.Tracker", "/downloads/movies/No.Tracker/No.Tracker.mkv", DateTime.UtcNow.AddDays(-50)));
        });
        await using var disposing = app;
        var record = (await RecordsAsync(app)).Single(r => r.Name == "No.Tracker");
        Assert.AreEqual((TorrentUse.NoLongerNeeded, false), (record.Use, record.CanGo), Describe([record]));
        StringAssert.Contains(record.Explanation, "It has no tracker, so no rule applies to it.");
    }

    [TestMethod]
    public async Task Checking_by_hand_says_what_it_found()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        var last = await app.LastActivityAsync();
        (await client.PostAsync("/api/torrents/check", null)).EnsureSuccessStatusCode();
        var activity = (await app.FinishJobsAsync(last)).Single();
        var records = await RecordsAsync(app);
        StringAssert.StartsWith(activity.Summary, $"{records.Count} torrents, ");
        StringAssert.Contains(activity.Summary, $" {records.Count(r => r.CanGo)} can be removed, which frees up ");
        Assert.AreEqual(records.Sum(r => r.SizeBytes), activity.Steps.Where(s => s.Message.EndsWith(" torrent") || s.Message.EndsWith(" torrents")).Sum(s => s.Bytes));
    }

    [TestMethod]
    public async Task Removing_a_rule_stops_what_was_still_waiting()
    {
        var (app, client) = await StartAsync();
        await using var disposing = app;
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        Assert.IsTrue((await RecordsAsync(app)).Any(r => r.CanGo));
        (await client.DeleteAsync("/api/torrents/rules/tracker.alpha.example")).EnsureSuccessStatusCode();
        await app.FinishJobsAsync();
        Assert.IsTrue((await RecordsAsync(app)).All(r => !r.CanGo));
        Assert.IsTrue((await app.ActivityTitlesAsync()).Contains("Remove the rule for tracker.alpha.example"));
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/torrents/rules/tracker.alpha.example")).StatusCode);

        // The same for what waits when a rule changes.
        await SaveRuleAsync(app, client, "tracker.alpha.example", 0);
        await app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Jobs.JobWorker>().Single().StopAsync(CancellationToken.None);
        Task<int> WaitingAsync() => app.QueryAsync(db => db.Jobs.CountAsync(j => j.GroupKey == TorrentCheck.GroupOf("tracker.alpha.example")));
        foreach (var isChange in new[] { true, false })
        {
            await app.ChangeAsync(db => Task.FromResult(db.Jobs.Add(Jobs.JobQueue.Create(JobKind.RemoveTorrent, new TorrentRemover.Payload(1, "abc", "Something", "tracker.alpha.example", ""), "Remove it", "Test", "Schedule", TorrentCheck.GroupOf("tracker.alpha.example")))));
            Assert.AreEqual(1, await WaitingAsync());
            if (isChange) (await client.PutAsJsonAsync("/api/torrents/rules", new { tracker = "tracker.alpha.example", mode = "Manual", minimumDays = 5 })).EnsureSuccessStatusCode();
            else (await client.DeleteAsync("/api/torrents/rules/tracker.alpha.example")).EnsureSuccessStatusCode();
            Assert.AreEqual(0, await WaitingAsync());
        }
    }

    [TestMethod]
    public void A_rule_says_what_it_asks_for()
    {
        Assert.AreEqual("Your rule for a.example has no minimum seeding time", TorrentJudge.Describe(new TrackerRule { Tracker = "a.example" }));
        Assert.AreEqual("Your rule for a.example requires 10 days of seeding or a ratio of 1.5", TorrentJudge.Describe(new TrackerRule { Tracker = "a.example", MinimumDays = 10, MinimumRatio = 1.5 }));
    }
}
