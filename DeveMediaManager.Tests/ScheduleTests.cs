using System.Net.Http.Json;
using DeveMediaManager.Activities;
using DeveMediaManager.Data;
using DeveMediaManager.FakeServices;
using DeveMediaManager.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeveMediaManager.Tests;

[TestClass]
public class ScheduleTests
{
    private sealed class CutOff(Microsoft.Extensions.Logging.ILogger logger) : Infrastructure.Worker(logger)
    {
        public TaskCompletionSource Started { get; } = new();
        public TaskCompletionSource Breaks { get; } = new();

        protected override async Task WorkAsync(CancellationToken stoppingToken)
        {
            Started.SetResult();
            await Task.WhenAny(Breaks.Task, Task.Delay(Timeout.Infinite, stoppingToken));
            throw new InvalidOperationException("The database was busy with a query.");
        }
    }

    /// <summary>
    /// Why a sync has to start. The app looks at the same clock, so it can be ahead of the test: then that sync is already in
    /// the activity, and nothing is due anymore.
    /// </summary>
    private static async Task<string?> GetReasonAsync(TestApp app) =>
        (await FindDueAsync(app))?.Reason ?? await app.QueryAsync(db => db.Activities.Where(a => a.Kind == ActivityKind.Sync && a.TriggeredBy == ActivityStart.Schedule).OrderByDescending(a => a.Id).Select(a => a.Reason).FirstOrDefaultAsync());

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task What_is_cut_off_because_the_app_stops_is_no_error(bool isStopping)
    {
        using var worker = new CutOff(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        await worker.StartAsync(CancellationToken.None);
        await worker.Started.Task;
        if (isStopping) await worker.StopAsync(CancellationToken.None);
        else worker.Breaks.SetResult();
        await Task.WhenAny(worker.ExecuteTask!);
        Assert.AreEqual(isStopping ? TaskStatus.RanToCompletion : TaskStatus.Faulted, worker.ExecuteTask!.Status, "a real problem is never hidden");
    }

    [TestMethod]
    public async Task A_sync_runs_when_the_last_one_is_long_enough_ago()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        Assert.IsNull(await FindDueAsync(app), "without services there is nothing to do");

        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        Assert.IsNull(await FindDueAsync(app));

        (await client.PutAsJsonAsync("/api/settings", new { syncIntervalHours = 12, keepActivityDays = 30 })).EnsureSuccessStatusCode();
        app.Clock.Advance(TimeSpan.FromHours(11));
        Assert.IsNull(await FindDueAsync(app));
        app.Clock.Advance(TimeSpan.FromHours(1));
        Assert.AreEqual("Runs every 12 hours", await GetReasonAsync(app));
    }

    [TestMethod]
    public async Task After_a_problem_the_next_sync_comes_sooner()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("radarr", "seerr");
        app.Fakes.Faults["seerr"] = FakeFault.Incomplete;
        await app.SyncAsync();

        app.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.IsNull(await FindDueAsync(app));
        app.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual("Not everything could be read the last time", await GetReasonAsync(app));
    }

    [TestMethod]
    public async Task After_an_update_it_starts_right_away_and_says_why()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("radarr");
        await app.ChangeAsync(db => db.Settings.ExecuteDeleteAsync());
        Assert.AreEqual("Nothing was copied from the services yet", await GetReasonAsync(app));
        await app.SyncAsync();
        await app.ChangeAsync(db => db.Settings.Where(s => s.Key == LibrarySync.AttemptedAtSetting).ExecuteDeleteAsync());
        Assert.AreEqual("This version looks at more than the one before", await GetReasonAsync(app));
    }

    [TestMethod]
    public async Task The_schedule_really_starts_a_sync()
    {
        await using var app = await TestApp.StartAsync();
        await app.AddServicesAsync("radarr");
        await app.SyncAsync();
        // The worker looks every minute.
        await TestApp.WaitUntilAsync(async () =>
        {
            app.Clock.Advance(TimeSpan.FromHours(7));
            return await app.QueryAsync(db => db.Activities.AnyAsync(a => a.TriggeredBy == ActivityStart.Schedule && a.Kind == ActivityKind.Sync && a.Status == ActivityStatus.Succeeded));
        }, "a sync by the schedule");
    }

    [TestMethod]
    public async Task Old_activity_is_cleaned_up_and_that_is_logged()
    {
        await using var app = await TestApp.StartAsync();
        var client = await app.LoginAsync();
        (await client.PutAsJsonAsync("/api/settings", new { syncIntervalHours = 24, keepActivityDays = 7 })).EnsureSuccessStatusCode();
        app.Clock.Advance(TimeSpan.FromDays(8));
        await FindDueAsync(app);

        await TestApp.WaitUntilAsync(async () => (await app.ActivityTitlesAsync()) is ["Clean up the log"], "only the line about the clean-up is left");
        StringAssert.Contains(await app.QueryAsync(db => db.Activities.Select(a => a.Summary).SingleAsync()), "2 old entries");
    }

    private static Task<SyncWorker.SyncRequest?> FindDueAsync(TestApp app) => app.Services.GetRequiredService<SyncWorker>().FindDueAsync(CancellationToken.None);
}
