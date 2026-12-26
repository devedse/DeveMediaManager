using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261226013339_Initial : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Activities",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Status = table.Column<string>(type: "TEXT", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: false),
                TriggeredBy = table.Column<string>(type: "TEXT", nullable: false),
                Summary = table.Column<string>(type: "TEXT", nullable: true),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                FinishedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                BytesFreed = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Activities", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FeatureSettings",
            columns: table => new
            {
                Key = table.Column<string>(type: "TEXT", nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FeatureSettings", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "ServiceConnections",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Type = table.Column<string>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                Url = table.Column<string>(type: "TEXT", nullable: false),
                EncryptedApiKey = table.Column<string>(type: "TEXT", nullable: true),
                Username = table.Column<string>(type: "TEXT", nullable: true),
                EncryptedPassword = table.Column<string>(type: "TEXT", nullable: true),
                CheckedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                CheckSucceeded = table.Column<bool>(type: "INTEGER", nullable: true),
                CheckMessage = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ServiceConnections", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Settings",
            columns: table => new
            {
                Key = table.Column<string>(type: "TEXT", nullable: false),
                Value = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Settings", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "Users",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Username = table.Column<string>(type: "TEXT", nullable: false, collation: "NOCASE"),
                PasswordHash = table.Column<string>(type: "TEXT", nullable: false),
                SecurityStamp = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Users", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ActivitySteps",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ActivityId = table.Column<long>(type: "INTEGER", nullable: false),
                At = table.Column<DateTime>(type: "TEXT", nullable: false),
                Level = table.Column<string>(type: "TEXT", nullable: false),
                Message = table.Column<string>(type: "TEXT", nullable: false),
                Path = table.Column<string>(type: "TEXT", nullable: true),
                Bytes = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ActivitySteps", x => x.Id);
                table.ForeignKey(
                    name: "FK_ActivitySteps_Activities_ActivityId",
                    column: x => x.ActivityId,
                    principalTable: "Activities",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MediaItems",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: false),
                ExternalId = table.Column<int>(type: "INTEGER", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                SortTitle = table.Column<string>(type: "TEXT", nullable: false),
                Year = table.Column<int>(type: "INTEGER", nullable: true),
                TmdbId = table.Column<int>(type: "INTEGER", nullable: true),
                TvdbId = table.Column<int>(type: "INTEGER", nullable: true),
                ImdbId = table.Column<string>(type: "TEXT", nullable: true),
                Path = table.Column<string>(type: "TEXT", nullable: true),
                Quality = table.Column<string>(type: "TEXT", nullable: true),
                Status = table.Column<string>(type: "TEXT", nullable: true),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                AddedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                EpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                EpisodeFileCount = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaItems", x => x.Id);
                table.ForeignKey(
                    name: "FK_MediaItems_ServiceConnections_ServiceConnectionId",
                    column: x => x.ServiceConnectionId,
                    principalTable: "ServiceConnections",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserPreferences",
            columns: table => new
            {
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                Key = table.Column<string>(type: "TEXT", nullable: false),
                Json = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserPreferences", x => new { x.UserId, x.Key });
                table.ForeignKey(
                    name: "FK_UserPreferences_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MediaPlays",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: false),
                ExternalId = table.Column<long>(type: "INTEGER", nullable: false),
                MediaItemId = table.Column<int>(type: "INTEGER", nullable: true),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                RatingKey = table.Column<string>(type: "TEXT", nullable: true),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Year = table.Column<int>(type: "INTEGER", nullable: true),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
                EpisodeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                EpisodeTitle = table.Column<string>(type: "TEXT", nullable: true),
                UserName = table.Column<string>(type: "TEXT", nullable: false),
                WatchedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                DurationSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                PercentComplete = table.Column<int>(type: "INTEGER", nullable: false),
                Completed = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaPlays", x => x.Id);
                table.ForeignKey(
                    name: "FK_MediaPlays_MediaItems_MediaItemId",
                    column: x => x.MediaItemId,
                    principalTable: "MediaItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_MediaPlays_ServiceConnections_ServiceConnectionId",
                    column: x => x.ServiceConnectionId,
                    principalTable: "ServiceConnections",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MediaRequests",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                MediaItemId = table.Column<int>(type: "INTEGER", nullable: false),
                UserName = table.Column<string>(type: "TEXT", nullable: false),
                RequestedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaRequests", x => x.Id);
                table.ForeignKey(
                    name: "FK_MediaRequests_MediaItems_MediaItemId",
                    column: x => x.MediaItemId,
                    principalTable: "MediaItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "MediaSeasons",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                MediaItemId = table.Column<int>(type: "INTEGER", nullable: false),
                SeasonNumber = table.Column<int>(type: "INTEGER", nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                EpisodeCount = table.Column<int>(type: "INTEGER", nullable: false),
                EpisodeFileCount = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaSeasons", x => x.Id);
                table.ForeignKey(
                    name: "FK_MediaSeasons_MediaItems_MediaItemId",
                    column: x => x.MediaItemId,
                    principalTable: "MediaItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Activities_StartedAt",
            table: "Activities",
            column: "StartedAt");

        migrationBuilder.CreateIndex(
            name: "IX_ActivitySteps_ActivityId",
            table: "ActivitySteps",
            column: "ActivityId");

        migrationBuilder.CreateIndex(
            name: "IX_MediaItems_ServiceConnectionId_ExternalId",
            table: "MediaItems",
            columns: new[] { "ServiceConnectionId", "ExternalId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MediaPlays_MediaItemId",
            table: "MediaPlays",
            column: "MediaItemId");

        migrationBuilder.CreateIndex(
            name: "IX_MediaPlays_ServiceConnectionId_ExternalId",
            table: "MediaPlays",
            columns: new[] { "ServiceConnectionId", "ExternalId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MediaPlays_WatchedAt",
            table: "MediaPlays",
            column: "WatchedAt");

        migrationBuilder.CreateIndex(
            name: "IX_MediaRequests_MediaItemId",
            table: "MediaRequests",
            column: "MediaItemId");

        migrationBuilder.CreateIndex(
            name: "IX_MediaSeasons_MediaItemId",
            table: "MediaSeasons",
            column: "MediaItemId");

        migrationBuilder.CreateIndex(
            name: "IX_Users_Username",
            table: "Users",
            column: "Username",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ActivitySteps");

        migrationBuilder.DropTable(
            name: "FeatureSettings");

        migrationBuilder.DropTable(
            name: "MediaPlays");

        migrationBuilder.DropTable(
            name: "MediaRequests");

        migrationBuilder.DropTable(
            name: "MediaSeasons");

        migrationBuilder.DropTable(
            name: "Settings");

        migrationBuilder.DropTable(
            name: "UserPreferences");

        migrationBuilder.DropTable(
            name: "Activities");

        migrationBuilder.DropTable(
            name: "MediaItems");

        migrationBuilder.DropTable(
            name: "Users");

        migrationBuilder.DropTable(
            name: "ServiceConnections");
    }
}
