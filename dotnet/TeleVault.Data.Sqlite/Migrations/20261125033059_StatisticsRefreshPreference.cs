using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125033059_StatisticsRefreshPreference : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "StatisticsRefreshMinutes",
            table: "ReaderPersonalSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);
        migrationBuilder.Sql("PRAGMA user_version = 17");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "StatisticsRefreshMinutes",
            table: "ReaderPersonalSettings");
        migrationBuilder.Sql("PRAGMA user_version = 16");
    }
}
