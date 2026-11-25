using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125130530_ReaderChatGrants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TelegramChatGrant",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramChatGrant", x => new { x.WorkspaceId, x.UserId, x.AccountId, x.PeerId });
                table.ForeignKey(
                    name: "FK_TelegramChatGrant_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TelegramChatGrant_WorkspaceMembership_WorkspaceId_UserId",
                    columns: x => new { x.WorkspaceId, x.UserId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TelegramChatGrant_WorkspaceId_AccountId_PeerId",
            table: "TelegramChatGrant",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });
        migrationBuilder.Sql("PRAGMA user_version = 21");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TelegramChatGrant");
        migrationBuilder.Sql("PRAGMA user_version = 20");
    }
}
