using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124210040_ViewerReactions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 6;");
        migrationBuilder.CreateTable(
            name: "ArchivedReactionSnapshot",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                Earlier = table.Column<bool>(type: "INTEGER", nullable: false),
                Counts = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedReactionSnapshot", x => new { x.WorkspaceId, x.AccountId, x.PeerId, x.SourceId, x.BatchId, x.Ordinal });
                table.ForeignKey(
                    name: "FK_ArchivedReactionSnapshot_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedReactionSnapshot_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedReactionSnapshot_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedReactionSnapshot_WorkspaceId_AccountId_BatchId",
            table: "ArchivedReactionSnapshot",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 5;");
        migrationBuilder.DropTable(
            name: "ArchivedReactionSnapshot");
    }
}
