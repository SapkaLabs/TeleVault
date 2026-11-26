using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124233503_StatisticsMenuPreference : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "StatisticsMenuHidden",
            table: "ReaderPersonalSettings",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
        migrationBuilder.Sql("PRAGMA user_version = 16");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "StatisticsMenuHidden",
            table: "ReaderPersonalSettings");
        migrationBuilder.Sql("PRAGMA user_version = 15");
    }
}
