using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261227105356_WhatWasImported : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "QueueDownloadId",
            table: "Leftovers",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "FilePath",
            table: "ImportRecords",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "QueueDownloadId",
            table: "Leftovers");

        migrationBuilder.DropColumn(
            name: "FilePath",
            table: "ImportRecords");
    }
}
