using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124153656_LocalAdministrator : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PasswordHash",
            table: "ApplicationUser",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RecoveryHashes",
            table: "ApplicationUser",
            type: "TEXT",
            nullable: true);

        migrationBuilder.Sql("PRAGMA user_version = 2;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 1;");
        migrationBuilder.DropColumn(
            name: "PasswordHash",
            table: "ApplicationUser");

        migrationBuilder.DropColumn(
            name: "RecoveryHashes",
            table: "ApplicationUser");
    }
}
