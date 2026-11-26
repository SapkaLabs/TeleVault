using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124221800_CapturedPins : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ArchivedPin",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Pinned = table.Column<bool>(type: "INTEGER", nullable: false),
                Changed = table.Column<bool>(type: "INTEGER", nullable: false),
                Pts = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedPin", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_ArchivedPin_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedPin_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedPin_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedPin_WorkspaceId_AccountId_BatchId",
            table: "ArchivedPin",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedPin_WorkspaceId_AccountId_PeerId_SourceId_Id",
            table: "ArchivedPin",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "SourceId", "Id" });
        migrationBuilder.Sql("PRAGMA user_version = 10");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ArchivedPin");
        migrationBuilder.Sql("PRAGMA user_version = 9");
    }
}
