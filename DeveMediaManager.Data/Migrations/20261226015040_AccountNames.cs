using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DeveMediaManager.Data.Migrations;

/// <inheritdoc />
public partial class _20261226015040_AccountNames : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AccountName",
            table: "MediaPlays",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AccountName",
            table: "MediaPlays");
    }
}
