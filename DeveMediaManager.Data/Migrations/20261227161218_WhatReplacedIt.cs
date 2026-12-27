using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261227161218_WhatReplacedIt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ItemId",
            table: "ImportRecords",
            type: "INTEGER",
            nullable: true);

        // The next sync reads the history of Radarr and Sonarr once more, and this starts that one right away.
        migrationBuilder.Sql("DELETE FROM \"Settings\" WHERE (\"Key\" LIKE 'ImportPaths:%' OR \"Key\" = 'LibraryAttemptedAt') AND EXISTS (SELECT 1 FROM \"ImportRecords\")");

        // Files that no torrent has are found in more places now, and nobody saw those yet.
        migrationBuilder.Sql("UPDATE \"FeatureSettings\" SET \"Auto_PausedBecause\" = 'This version also finds what doesn''t belong to a torrent inside the folder of that torrent. Look at the list, and turn it on again if it is right.' WHERE \"Key\" = 'leftovers' AND \"Mode\" = 'Auto' AND \"Auto_PausedBecause\" IS NULL AND \"OptionsJson\" LIKE '%WithoutTorrent%'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ItemId",
            table: "ImportRecords");
    }
}
