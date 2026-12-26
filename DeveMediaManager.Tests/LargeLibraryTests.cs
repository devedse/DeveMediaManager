using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;

namespace DeveMediaManager.Tests;

[TestClass]
public class LargeLibraryTests
{
    [TestMethod]
    public async Task A_big_library_stays_fast()
    {
        var fakes = FakeLibrary.Create(DateTime.UtcNow, movies: 2000, series: 500);
        await using var app = await TestApp.StartAsync(fakes);
        var client = await app.LoginAsync();
        await app.AddServicesAsync("plex", "radarr", "sonarr", "tautulli", "seerr");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var activity = await app.SyncAsync();
        var firstSync = watch.Elapsed;
        Assert.AreEqual(ActivityStatus.Succeeded, activity.Status, activity.Summary);

        watch.Restart();
        await app.SyncAsync();
        var secondSync = watch.Elapsed;
        await app.GetLibraryAsync(client, MediaKind.Series);
        watch.Restart();
        var movies = await app.GetLibraryAsync(client, MediaKind.Movie);
        var series = await app.GetLibraryAsync(client, MediaKind.Series);
        var pages = watch.Elapsed;

        Console.WriteLine($"{movies.Items.Count + series.Items.Count} titles and {fakes.Plays.Count} plays. First sync {firstSync.TotalSeconds:0.0} s, next sync {secondSync.TotalSeconds:0.0} s, both pages {pages.TotalSeconds:0.0} s.");
        Assert.AreEqual(fakes.Titles.Count, movies.Items.Count + series.Items.Count);
        // Generous, because build machines are slow. What matters is that it doesn't grow out of control.
        Assert.IsLessThan(90, firstSync.TotalSeconds);
        Assert.IsLessThan(20, secondSync.TotalSeconds);
        Assert.IsLessThan(10, pages.TotalSeconds);
    }
}
