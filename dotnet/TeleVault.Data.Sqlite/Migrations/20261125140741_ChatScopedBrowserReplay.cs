using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125140741_ChatScopedBrowserReplay : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AffectsAllChats",
            table: "BrowserNotification",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "BrowserNotificationChat",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                NotificationId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BrowserNotificationChat", x => new { x.WorkspaceId, x.NotificationId, x.AccountId, x.PeerId });
                table.ForeignKey(
                    name: "FK_BrowserNotificationChat_BrowserNotification_WorkspaceId_NotificationId",
                    columns: x => new { x.WorkspaceId, x.NotificationId },
                    principalTable: "BrowserNotification",
                    principalColumns: new[] { "WorkspaceId", "Id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_BrowserNotificationChat_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BrowserNotificationChat_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BrowserNotificationChat_WorkspaceId_AccountId_PeerId",
            table: "BrowserNotificationChat",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });
        migrationBuilder.Sql("PRAGMA user_version = 24");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BrowserNotificationChat");

        migrationBuilder.DropColumn(
            name: "AffectsAllChats",
            table: "BrowserNotification");
        migrationBuilder.Sql("PRAGMA user_version = 23");
    }
}
