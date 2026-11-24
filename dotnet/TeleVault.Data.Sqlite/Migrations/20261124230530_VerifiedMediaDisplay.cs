using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124230530_VerifiedMediaDisplay : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "VerifiedHeight",
            table: "MediaAcquisition",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "VerifiedWidth",
            table: "MediaAcquisition",
            type: "INTEGER",
            nullable: true);
        migrationBuilder.Sql("PRAGMA user_version = 13");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "VerifiedHeight",
            table: "MediaAcquisition");

        migrationBuilder.DropColumn(
            name: "VerifiedWidth",
            table: "MediaAcquisition");
        migrationBuilder.Sql("PRAGMA user_version = 12");
    }
}
