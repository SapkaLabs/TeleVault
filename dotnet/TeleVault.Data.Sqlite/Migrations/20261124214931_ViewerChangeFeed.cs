using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124214931_ViewerChangeFeed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 8;");
        migrationBuilder.CreateTable(
            name: "ReaderChangeSettings",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                Period = table.Column<int>(type: "INTEGER", nullable: false),
                SeenThrough = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ReaderChangeSettings", x => new { x.WorkspaceId, x.AccountId, x.UserId });
                table.ForeignKey(
                    name: "FK_ReaderChangeSettings_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ReaderChangeSettings_WorkspaceMembership_WorkspaceId_UserId",
                    columns: x => new { x.WorkspaceId, x.UserId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_BatchId_Id",
            table: "MessageObservationRow",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId", "Id" },
            filter: "Deleted = 1 OR EditedAt IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_CaptureBatch_WorkspaceId_AccountId_ObservedAt_Id",
            table: "CaptureBatch",
            columns: new[] { "WorkspaceId", "AccountId", "ObservedAt", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedTranscript_WorkspaceId_AccountId_Id",
            table: "ArchivedTranscript",
            columns: new[] { "WorkspaceId", "AccountId", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedTranscript_WorkspaceId_AccountId_ObservedAt_Id",
            table: "ArchivedTranscript",
            columns: new[] { "WorkspaceId", "AccountId", "ObservedAt", "Id" },
            filter: "State = 1");

        migrationBuilder.CreateIndex(
            name: "IX_ReaderChangeSettings_WorkspaceId_UserId",
            table: "ReaderChangeSettings",
            columns: new[] { "WorkspaceId", "UserId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 7;");
        migrationBuilder.DropTable(
            name: "ReaderChangeSettings");

        migrationBuilder.DropIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_BatchId_Id",
            table: "MessageObservationRow");

        migrationBuilder.DropIndex(
            name: "IX_CaptureBatch_WorkspaceId_AccountId_ObservedAt_Id",
            table: "CaptureBatch");

        migrationBuilder.DropIndex(
            name: "IX_ArchivedTranscript_WorkspaceId_AccountId_Id",
            table: "ArchivedTranscript");

        migrationBuilder.DropIndex(
            name: "IX_ArchivedTranscript_WorkspaceId_AccountId_ObservedAt_Id",
            table: "ArchivedTranscript");
    }
}
