using DeveMediaManager.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DeveMediaManager.Tests;

/// <summary>Someone who already used the app gets the new version on top of the database of the old one.</summary>
[TestClass]
public class UpdateTests
{
    [TestMethod]
    public async Task What_the_version_before_stored_stays_and_nothing_is_automatic()
    {
        var file = Path.GetTempFileName();
        try
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
            await db.GetService<IMigrator>().MigrateAsync("20261226024214_CompleteLibrary");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Settings" ("Key", "Value") VALUES ('LibraryAttemptedAt', '2026-01-01T00:00:00Z'), ('LibrarySyncedAt', '2026-01-01T00:00:00Z');
                INSERT INTO "FeatureSettings" ("Key", "Enabled", "MinimumPercent") VALUES ('torrents', 1, 10), ('movies', 1, 25);
                """);
            await db.Database.MigrateAsync();
            var features = await db.FeatureSettings.AsNoTracking().OrderBy(f => f.Key).ToListAsync();
            Assert.AreEqual(2, features.Count);
            Assert.IsTrue(features.All(f => f is { Enabled: true, Mode: RemovalMode.Manual, Auto.PausedBecause: null }));
            Assert.AreEqual(25, features[0].MinimumPercent);
            CollectionAssert.AreEqual(new[] { "LibrarySyncedAt" }, await db.Settings.Select(s => s.Key).ToListAsync(), "a sync starts right away, because this version needs more than the one before");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>What was imported before doesn't have the whole path yet. The next sync fills it in; until then it isn't known.</summary>
    [TestMethod]
    public async Task Rules_and_imports_of_the_version_before_stay()
    {
        var file = Path.GetTempFileName();
        try
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
            await db.GetService<IMigrator>().MigrateAsync("20261226165434_Cleanup");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "ImportRecords" ("ServiceConnectionId", "ExternalId", "DownloadId", "SourceTitle", "FileName", "ImportedAt") VALUES (1, 7, 'ABC', 'A.Title.2001', 'a.title.mkv', '2026-01-01 00:00:00');
                INSERT INTO "TitleRules" ("Name", "Kind", "FiltersJson", "Mode", "CreatedAt", "Auto_Confirmed", "Auto_PausedBecause") VALUES ('Old movies', 'Movie', '{{}}', 'Auto', '2026-01-01 00:00:00', 3, 'Something'), ('By hand', 'Series', '{{}}', 'Manual', '2026-01-01 00:00:00', 0, NULL);
                INSERT INTO "Jobs" ("Kind", "PayloadJson", "Title", "Reason", "TriggeredBy", "GroupKey", "CreatedAt") VALUES ('RemoveTitle', '{{"itemId":1}}', 'Remove A Title', 'Chosen by hand', 'demo', 'by-hand:1', '2026-01-01 00:00:00');
                """);
            await db.Database.MigrateAsync();
            Assert.IsFalse(db.Database.HasPendingModelChanges(), "the last migration has everything that the code has");
            var record = await db.ImportRecords.SingleAsync();
            Assert.AreEqual(("ABC", "a.title.mkv", null), (record.DownloadId, record.FileName, record.FilePath));
            var rules = await db.TitleRules.OrderBy(r => r.Id).ToListAsync();
            Assert.AreEqual((RemovalMode.Auto, 3, "Something"), (rules[0].Mode, rules[0].Auto.Confirmed, rules[0].Auto.PausedBecause));
            Assert.AreEqual(RemovalMode.Manual, rules[1].Mode);
            Assert.AreEqual("Remove A Title", (await db.Jobs.SingleAsync()).Title);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>An update never leaves out something by itself, and what was read before is there right away.</summary>
    [TestMethod]
    public async Task Every_library_still_counts_after_an_update()
    {
        var file = Path.GetTempFileName();
        try
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
            await db.GetService<IMigrator>().MigrateAsync("20261227105356_WhatWasImported");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "ServiceConnections" ("Id", "Type", "Name", "Url", "AcceptAnyCertificate", "FollowsServer", "HasOwnSignIn") VALUES (1, 'plex', 'Plex', 'http://plex.example', 0, 0, 0);
                INSERT INTO "MediaItems" ("ServiceConnectionId", "ExternalId", "Kind", "Title", "SortTitle", "SizeBytes", "EpisodeCount", "EpisodeFileCount", "Genres", "Languages", "OtherPaths", "ServerKeys", "Tags", "Library") VALUES (1, 7, 'Movie', 'A Title', 'a title', 5, 0, 0, '[]', '[]', '[]', '[]', '[]', 'Movies');
                """);
            await db.Database.MigrateAsync();
            Assert.IsEmpty((await db.ServiceConnections.SingleAsync()).LeftOutLibraries);
            var item = await db.MediaItems.SingleAsync();
            Assert.AreEqual(("A Title", "Movies", false, 0), (item.Title, item.Library, item.IsLeftOut, item.LibraryIds.Count));
            await DeveMediaManager.Library.ServerLibraries.MarkAsync(db, CancellationToken.None);
            Assert.AreEqual(1, await db.MediaItems.CountAsync(), "also before the next sync says in which library it is");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    [DataRow("[]", false, DisplayName = "not known yet")]
    [DataRow("[\"server:1\"]", true, DisplayName = "known already")]
    public async Task A_sync_starts_right_away_when_the_library_of_a_title_is_not_known_yet(string libraries, bool waits)
    {
        var file = Path.GetTempFileName();
        try
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
            await db.GetService<IMigrator>().MigrateAsync("20261227125013_ServerLibraries");
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "Settings" ("Key", "Value") VALUES ('LibraryAttemptedAt', '2026-01-01T00:00:00Z');
                INSERT INTO "ServiceConnections" ("Id", "Type", "Name", "Url", "AcceptAnyCertificate", "FollowsServer", "HasOwnSignIn") VALUES (1, 'plex', 'Plex', 'http://plex.example', 0, 0, 0);
                INSERT INTO "MediaItems" ("ServiceConnectionId", "ExternalId", "Kind", "Title", "SortTitle", "SizeBytes", "EpisodeCount", "EpisodeFileCount", "Genres", "Languages", "OtherPaths", "ServerKeys", "Tags", "Library", "LibraryIds") VALUES (1, 7, 'Movie', 'A Title', 'a title', 5, 0, 0, '[]', '[]', '[]', '[]', '[]', 'Movies', {libraries});
                """);
            await db.Database.MigrateAsync();
            Assert.AreEqual(waits, await db.Settings.AnyAsync(s => s.Key == "LibraryAttemptedAt"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    [DataRow("Auto", "[\"Failed\",\"WithoutTorrent\"]", true)]
    [DataRow("Auto", "[\"Failed\"]", false)]
    [DataRow("Manual", "[\"WithoutTorrent\"]", false)]
    public async Task Leftovers_that_are_found_in_more_places_are_seen_by_someone_first(string mode, string reasons, bool isPaused)
    {
        var file = Path.GetTempFileName();
        try
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
            await db.GetService<IMigrator>().MigrateAsync("20261227141811_ReadLibrariesAgain");
            var options = $$"""{"minimumDays":7,"reasons":{{reasons}}}""";
            await db.Database.ExecuteSqlAsync($"""INSERT INTO "FeatureSettings" ("Key", "Enabled", "MinimumPercent", "Mode", "OptionsJson", "Auto_Confirmed") VALUES ('leftovers', 1, 0, {mode}, {options}, 0)""");
            await db.Database.MigrateAsync();
            Assert.AreEqual(isPaused, (await db.FeatureSettings.SingleAsync()).Auto.PausedBecause is not null);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    public async Task The_history_of_Radarr_is_read_once_more_to_know_what_replaced_a_download()
    {
        var file = Path.GetTempFileName();
        try
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);
            await db.GetService<IMigrator>().MigrateAsync("20261227141811_ReadLibrariesAgain");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Settings" ("Key", "Value") VALUES ('LibraryAttemptedAt', '2026-01-01T00:00:00Z'), ('ImportPaths:1', 'read'), ('Other', 'stays');
                INSERT INTO "ImportRecords" ("ServiceConnectionId", "ExternalId", "DownloadId", "SourceTitle", "FileName", "FilePath", "ImportedAt") VALUES (1, 7, 'ABC', 'A.Title.2001', 'a.title.mkv', '/downloads/a.title.mkv', '2026-01-01 00:00:00');
                """);
            await db.Database.MigrateAsync();
            Assert.AreEqual("Other", (await db.Settings.SingleAsync()).Key);
            Assert.AreEqual(("/downloads/a.title.mkv", null), ((await db.ImportRecords.SingleAsync()).FilePath, (await db.ImportRecords.SingleAsync()).ItemId));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
