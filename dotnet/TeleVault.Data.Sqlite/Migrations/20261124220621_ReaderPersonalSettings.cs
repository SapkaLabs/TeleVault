using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124220621_ReaderPersonalSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ReaderPersonalSettings",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                Wallpaper = table.Column<int>(type: "INTEGER", nullable: false),
                WallpaperMime = table.Column<string>(type: "TEXT", nullable: true),
                WallpaperImage = table.Column<byte[]>(type: "BLOB", nullable: true),
                Notifications = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ReaderPersonalSettings", x => new { x.WorkspaceId, x.UserId });
                table.ForeignKey(
                    name: "FK_ReaderPersonalSettings_WorkspaceMembership_WorkspaceId_UserId",
                    columns: x => new { x.WorkspaceId, x.UserId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ReaderPersonalSettings_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql("PRAGMA user_version = 9");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ReaderPersonalSettings");
        migrationBuilder.Sql("PRAGMA user_version = 8");
    }
}
