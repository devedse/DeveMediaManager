using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261227125013_ServerLibraries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LeftOutLibraries",
            table: "ServiceConnections",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<bool>(
            name: "IsLeftOut",
            table: "MediaItems",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "LibraryIds",
            table: "MediaItems",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LeftOutLibraries",
            table: "ServiceConnections");

        migrationBuilder.DropColumn(
            name: "IsLeftOut",
            table: "MediaItems");

        migrationBuilder.DropColumn(
            name: "LibraryIds",
            table: "MediaItems");
    }
}
