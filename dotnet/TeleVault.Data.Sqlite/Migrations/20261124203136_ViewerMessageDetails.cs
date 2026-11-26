using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124203136_ViewerMessageDetails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
            migrationBuilder.Sql("PRAGMA user_version = 5;");
        migrationBuilder.AddColumn<string>(
            name: "Detail",
            table: "MessageObservationRow",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "PollId",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ArchivedPollSnapshot",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PollId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                Detail = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedPollSnapshot", x => new { x.WorkspaceId, x.AccountId, x.PollId, x.BatchId, x.Ordinal });
                table.ForeignKey(
                    name: "FK_ArchivedPollSnapshot_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedPollSnapshot_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_PollId",
            table: "MessageObservationRow",
            columns: new[] { "WorkspaceId", "AccountId", "PollId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedPollSnapshot_WorkspaceId_AccountId_BatchId",
            table: "ArchivedPollSnapshot",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
            migrationBuilder.Sql("PRAGMA user_version = 4;");
        migrationBuilder.DropTable(
            name: "ArchivedPollSnapshot");

        migrationBuilder.DropIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_PollId",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "Detail",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "PollId",
            table: "MessageObservationRow");
    }
}
