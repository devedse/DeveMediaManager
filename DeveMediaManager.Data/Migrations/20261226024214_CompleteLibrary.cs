using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261226024214_CompleteLibrary : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Requests didn't say which service they came from. The sync after this update fetches them again. A new table instead
        // of a changed one, because SQLite can't add a foreign key without leaving the transaction.
        migrationBuilder.DropTable(name: "MediaRequests");
        migrationBuilder.CreateTable(
            name: "MediaRequests",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                ServiceConnectionId = table.Column<int>(type: "INTEGER", nullable: false),
                MediaItemId = table.Column<int>(type: "INTEGER", nullable: false),
                UserName = table.Column<string>(type: "TEXT", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: true),
                AccountName = table.Column<string>(type: "TEXT", nullable: true),
                Person = table.Column<string>(type: "TEXT", nullable: false),
                RequestedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Seasons = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaRequests", x => x.Id);
                table.ForeignKey("FK_MediaRequests_MediaItems_MediaItemId", x => x.MediaItemId, "MediaItems", "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_MediaRequests_ServiceConnections_ServiceConnectionId", x => x.ServiceConnectionId, "ServiceConnections", "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex(name: "IX_MediaRequests_MediaItemId", table: "MediaRequests", column: "MediaItemId");
        migrationBuilder.CreateIndex(name: "IX_MediaRequests_ServiceConnectionId", table: "MediaRequests", column: "ServiceConnectionId");
        migrationBuilder.Sql("DELETE FROM Settings WHERE Key = 'LibrarySyncedAt';");

        migrationBuilder.AddColumn<bool>(
            name: "AcceptAnyCertificate",
            table: "ServiceConnections",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "DownSince",
            table: "ServiceConnections",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "FollowsServer",
            table: "ServiceConnections",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "HasOwnSignIn",
            table: "ServiceConnections",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "ServerId",
            table: "ServiceConnections",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SyncProblem",
            table: "ServiceConnections",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "SyncedAt",
            table: "ServiceConnections",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EpisodesOnDisk",
            table: "MediaSeasons",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<long>(
            name: "AccountId",
            table: "MediaPlays",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "GroupId",
            table: "MediaPlays",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsDuplicate",
            table: "MediaPlays",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "IsMarked",
            table: "MediaPlays",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "Person",
            table: "MediaPlays",
            type: "TEXT",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<DateTime>(
            name: "StartedAt",
            table: "MediaPlays",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Certification",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EpisodesVersion",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "FileKey",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Genres",
            table: "MediaItems",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<string>(
            name: "Languages",
            table: "MediaItems",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<string>(
            name: "Library",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "Monitored",
            table: "MediaItems",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PosterVersion",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Rating",
            table: "MediaItems",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Resolution",
            table: "MediaItems",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "RuntimeMinutes",
            table: "MediaItems",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Studio",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Tags",
            table: "MediaItems",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<string>(
            name: "VideoCodec",
            table: "MediaItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "MinimumPercent",
            table: "FeatureSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: 10);

        migrationBuilder.Sql("UPDATE MediaPlays SET Person = UserName;");

        migrationBuilder.CreateTable(
            name: "MediaPosters",
            columns: table => new
            {
                MediaItemId = table.Column<int>(type: "INTEGER", nullable: false),
                Version = table.Column<string>(type: "TEXT", nullable: false),
                ContentType = table.Column<string>(type: "TEXT", nullable: false),
                Bytes = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaPosters", x => x.MediaItemId);
                table.ForeignKey(
                    name: "FK_MediaPosters_MediaItems_MediaItemId",
                    column: x => x.MediaItemId,
                    principalTable: "MediaItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_MediaRequests_ServiceConnections_ServiceConnectionId",
            table: "MediaRequests");

        migrationBuilder.DropTable(
            name: "MediaPosters");

        migrationBuilder.DropIndex(
            name: "IX_MediaRequests_ServiceConnectionId",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "AcceptAnyCertificate",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "DownSince",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "FollowsServer",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "HasOwnSignIn",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "ServerId",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "SyncProblem",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "SyncedAt",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "EpisodesOnDisk",
            table: "MediaSeasons");

        migrationBuilder.DropColumn(
            name: "AccountId",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "AccountName",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "Person",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "Seasons",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "ServiceConnectionId",
            table: "MediaRequests");

        migrationBuilder.DropColumn(
            name: "AccountId",
            table: "MediaPlays");

        migrationBuilder.DropColumn(
            name: "GroupId",
            table: "MediaPlays");

        migrationBuilder.DropColumn(
            name: "IsDuplicate",
            table: "MediaPlays");

        migrationBuilder.DropColumn(
            name: "IsMarked",
            table: "MediaPlays");

        migrationBuilder.DropColumn(
            name: "Person",
            table: "MediaPlays");

        migrationBuilder.DropColumn(
            name: "StartedAt",
            table: "MediaPlays");

        migrationBuilder.DropColumn(
            name: "Certification",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "EpisodesVersion",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "FileKey",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Genres",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Languages",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Library",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Monitored",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "PosterVersion",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Rating",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Resolution",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "RuntimeMinutes",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Studio",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "Tags",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "VideoCodec",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "MinimumPercent",
            table: "FeatureSettings");
    }
}
