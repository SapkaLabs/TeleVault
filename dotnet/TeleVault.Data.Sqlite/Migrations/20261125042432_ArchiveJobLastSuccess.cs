using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125042432_ArchiveJobLastSuccess : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "LastSuccessAt",
            table: "ArchiveJob",
            type: "INTEGER",
            nullable: true);
        migrationBuilder.Sql("PRAGMA user_version = 18");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LastSuccessAt",
            table: "ArchiveJob");
        migrationBuilder.Sql("PRAGMA user_version = 17");
    }
}
