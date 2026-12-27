using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261227141811_ReadLibrariesAgain : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The version before didn't know in which library of the media server a title is, and only a sync tells. This starts one right away.
        migrationBuilder.Sql("DELETE FROM \"Settings\" WHERE \"Key\" = 'LibraryAttemptedAt' AND EXISTS (SELECT 1 FROM \"MediaItems\" WHERE \"Library\" IS NOT NULL AND \"LibraryIds\" = '[]')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {

    }
}
