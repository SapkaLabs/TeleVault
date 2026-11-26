using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125132520_LocalReaderNames : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LocalReaderName",
            table: "ApplicationUser",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_ApplicationUser_LocalReaderName",
            table: "ApplicationUser",
            column: "LocalReaderName",
            unique: true);
        migrationBuilder.Sql("PRAGMA user_version = 22");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ApplicationUser_LocalReaderName",
            table: "ApplicationUser");

        migrationBuilder.DropColumn(
            name: "LocalReaderName",
            table: "ApplicationUser");
        migrationBuilder.Sql("PRAGMA user_version = 21");
    }
}
