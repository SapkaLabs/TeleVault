using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125135811_RetainedAttachmentThumbnails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "Thumbnail",
            table: "MediaRevision",
            type: "BLOB",
            nullable: true);
        migrationBuilder.Sql("PRAGMA user_version = 23");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Thumbnail",
            table: "MediaRevision");
        migrationBuilder.Sql("PRAGMA user_version = 22");
    }
}
