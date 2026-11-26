using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124200344_ViewerArchiveMetadata : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
            migrationBuilder.Sql("PRAGMA user_version = 3;");
        migrationBuilder.AddColumn<bool>(
            name: "TelegramArchived",
            table: "Peer",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TextEntities",
            table: "MessageObservationRow",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "TelegramChatFolder",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                Emoji = table.Column<string>(type: "TEXT", nullable: true),
                Position = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramChatFolder", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_TelegramChatFolder_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TelegramPeerAlias",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramPeerAlias", x => new { x.WorkspaceId, x.AccountId, x.Name, x.PeerId });
                table.ForeignKey(
                    name: "FK_TelegramPeerAlias_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TelegramPeerAlias_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TelegramChatFolderMember",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                FolderId = table.Column<int>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramChatFolderMember", x => new { x.WorkspaceId, x.AccountId, x.FolderId, x.PeerId });
                table.ForeignKey(
                    name: "FK_TelegramChatFolderMember_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TelegramChatFolderMember_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TelegramChatFolderMember_TelegramChatFolder_WorkspaceId_AccountId_FolderId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.FolderId },
                    principalTable: "TelegramChatFolder",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TelegramChatFolderMember_WorkspaceId_AccountId_PeerId",
            table: "TelegramChatFolderMember",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });

        migrationBuilder.CreateIndex(
            name: "IX_TelegramPeerAlias_WorkspaceId_AccountId_PeerId",
            table: "TelegramPeerAlias",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
            migrationBuilder.Sql("PRAGMA user_version = 2;");
        migrationBuilder.DropTable(
            name: "TelegramChatFolderMember");

        migrationBuilder.DropTable(
            name: "TelegramPeerAlias");

        migrationBuilder.DropTable(
            name: "TelegramChatFolder");

        migrationBuilder.DropColumn(
            name: "TelegramArchived",
            table: "Peer");

        migrationBuilder.DropColumn(
            name: "TextEntities",
            table: "MessageObservationRow");
    }
}
