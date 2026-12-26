using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261226165434_Cleanup : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ExternalId",
            table: "MediaRequests",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ExternalMediaId",
            table: "MediaRequests",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Doubt",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "NewestEpisodeAt",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "OtherPaths",
            table: "MediaItems",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<string>(
            name: "ServerKeys",
            table: "MediaItems",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<int>(
            name: "Auto_Confirmed",
            table: "FeatureSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "Auto_LastResult",
            table: "FeatureSettings",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "Auto_LastRunAt",
            table: "FeatureSettings",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Auto_PausedBecause",
            table: "FeatureSettings",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Mode",
            table: "FeatureSettings",
            type: "TEXT",
            nullable: false,
            defaultValue: "Manual");

        migrationBuilder.AddColumn<string>(
            name: "OptionsJson",
            table: "FeatureSettings",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "DuplicateSets",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                FreesBytes = table.Column<long>(type: "INTEGER", nullable: false),
                State = table.Column<string>(type: "TEXT", nullable: false),
                Explanation = table.Column<string>(type: "TEXT", nullable: true),
                Files = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DuplicateSets", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ImportRecords",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: false),
                ExternalId = table.Column<long>(type: "INTEGER", nullable: false),
                DownloadId = table.Column<string>(type: "TEXT", nullable: true),
                SourceTitle = table.Column<string>(type: "TEXT", nullable: true),
                FileName = table.Column<string>(type: "TEXT", nullable: true),
                ImportedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ImportRecords", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Jobs",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                PayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: false),
                TriggeredBy = table.Column<string>(type: "TEXT", nullable: false),
                GroupKey = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Jobs", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "KeptTitles",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                RuleId = table.Column<int>(type: "INTEGER", nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Key = table.Column<string>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Year = table.Column<int>(type: "INTEGER", nullable: true),
                TmdbId = table.Column<int>(type: "INTEGER", nullable: true),
                TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: true),
                ExternalId = table.Column<int>(type: "INTEGER", nullable: true),
                KeptBy = table.Column<string>(type: "TEXT", nullable: false),
                KeptAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KeptTitles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Leftovers",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: false),
                Path = table.Column<string>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: false),
                Explanation = table.Column<string>(type: "TEXT", nullable: false),
                IsFolder = table.Column<bool>(type: "INTEGER", nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                FreesBytes = table.Column<long>(type: "INTEGER", nullable: false),
                ChangedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                CanGo = table.Column<bool>(type: "INTEGER", nullable: false),
                QueueConnectionId = table.Column<int>(type: "INTEGER", nullable: true),
                QueueId = table.Column<int>(type: "INTEGER", nullable: true),
                Files = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Leftovers", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "TitleRules",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                FiltersJson = table.Column<string>(type: "TEXT", nullable: false),
                Mode = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Auto_Confirmed = table.Column<int>(type: "INTEGER", nullable: false),
                Auto_LastResult = table.Column<string>(type: "TEXT", nullable: true),
                Auto_LastRunAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                Auto_PausedBecause = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TitleRules", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Torrents",
            columns: table => new
            {
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: false),
                Hash = table.Column<string>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                Tracker = table.Column<string>(type: "TEXT", nullable: true),
                Category = table.Column<string>(type: "TEXT", nullable: true),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                Use = table.Column<string>(type: "TEXT", nullable: false),
                UnusedBytes = table.Column<long>(type: "INTEGER", nullable: false),
                FreesBytes = table.Column<long>(type: "INTEGER", nullable: false),
                CanGo = table.Column<bool>(type: "INTEGER", nullable: false),
                CanGoAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                Explanation = table.Column<string>(type: "TEXT", nullable: false),
                SharesFiles = table.Column<bool>(type: "INTEGER", nullable: false),
                MayBeOnlyCopy = table.Column<bool>(type: "INTEGER", nullable: false),
                AddedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                IsStopped = table.Column<bool>(type: "INTEGER", nullable: false),
                SeedingSeconds = table.Column<long>(type: "INTEGER", nullable: false),
                Ratio = table.Column<double>(type: "REAL", nullable: true),
                MediaItemId = table.Column<int>(type: "INTEGER", nullable: true),
                CheckedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Files = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Torrents", x => new { x.ServiceConnectionId, x.Hash });
                table.ForeignKey(
                    name: "FK_Torrents_MediaItems_MediaItemId",
                    column: x => x.MediaItemId,
                    principalTable: "MediaItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_Torrents_ServiceConnections_ServiceConnectionId",
                    column: x => x.ServiceConnectionId,
                    principalTable: "ServiceConnections",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TrackerRules",
            columns: table => new
            {
                Tracker = table.Column<string>(type: "TEXT", nullable: false),
                Mode = table.Column<string>(type: "TEXT", nullable: false),
                MinimumDays = table.Column<double>(type: "REAL", nullable: false),
                MinimumRatio = table.Column<double>(type: "REAL", nullable: true),
                Auto_Confirmed = table.Column<int>(type: "INTEGER", nullable: false),
                Auto_LastResult = table.Column<string>(type: "TEXT", nullable: true),
                Auto_LastRunAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                Auto_PausedBecause = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TrackerRules", x => x.Tracker);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ImportRecords_DownloadId",
            table: "ImportRecords",
            column: "DownloadId");

        migrationBuilder.CreateIndex(
            name: "IX_ImportRecords_ServiceConnectionId_ExternalId_ImportedAt",
            table: "ImportRecords",
            columns: new[] { "ServiceConnectionId", "ExternalId", "ImportedAt" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Jobs_GroupKey",
            table: "Jobs",
            column: "GroupKey");

        migrationBuilder.CreateIndex(
            name: "IX_KeptTitles_Kind_Key_RuleId",
            table: "KeptTitles",
            columns: new[] { "Kind", "Key", "RuleId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Leftovers_Path",
            table: "Leftovers",
            column: "Path",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Torrents_MediaItemId",
            table: "Torrents",
            column: "MediaItemId");

        // This version reads more from the services than the one before, so the first sync shouldn't wait for hours.
        migrationBuilder.Sql("DELETE FROM \"Settings\" WHERE \"Key\" = 'LibraryAttemptedAt'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DuplicateSets");

        migrationBuilder.DropTable(
            name: "ImportRecords");

        migrationBuilder.DropTable(
            name: "Jobs");

        migrationBuilder.DropTable(
            name: "KeptTitles");

        migrationBuilder.DropTable(
            name: "Leftovers");

        migrationBuilder.DropTable(
            name: "TitleRules");

        migrationBuilder.DropTable(
            name: "Torrents");

        migrationBuilder.DropTable(
            name: "TrackerRules");

        migrationBuilder.DropColumn(
            name: "ExternalId",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "ExternalMediaId",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "Doubt",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "NewestEpisodeAt",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "OtherPaths",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "ServerKeys",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Auto_Confirmed",
            table: "FeatureSettings");

        migrationBuilder.DropColumn(
            name: "Auto_LastResult",
            table: "FeatureSettings");

        migrationBuilder.DropColumn(
            name: "Auto_LastRunAt",
            table: "FeatureSettings");

        migrationBuilder.DropColumn(
            name: "Auto_PausedBecause",
            table: "FeatureSettings");

        migrationBuilder.DropColumn(
            name: "Mode",
            table: "FeatureSettings");

        migrationBuilder.DropColumn(
            name: "OptionsJson",
            table: "FeatureSettings");
    }
}
