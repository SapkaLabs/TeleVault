using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124232655_RetainedCustomEmoji : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DisplayAlt",
            table: "MediaAcquisition",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_MediaRevision_WorkspaceId_AccountId_Kind_SourceId",
            table: "MediaRevision",
            columns: new[] { "WorkspaceId", "AccountId", "Kind", "SourceId" },
            filter: "\"Kind\" = 4");
        migrationBuilder.Sql("PRAGMA user_version = 15");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MediaRevision_WorkspaceId_AccountId_Kind_SourceId",
            table: "MediaRevision");

        migrationBuilder.DropColumn(
            name: "DisplayAlt",
            table: "MediaAcquisition");
        migrationBuilder.Sql("PRAGMA user_version = 14");
    }
}
