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
}
