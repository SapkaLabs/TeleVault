using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124231641_RecoverOlderDetails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DetailRecoveryRun",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                JobId = table.Column<long>(type: "INTEGER", nullable: false),
                NextBefore = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DetailRecoveryRun", x => new { x.WorkspaceId, x.AccountId, x.JobId });
                table.ForeignKey(
                    name: "FK_DetailRecoveryRun_ArchiveJob_WorkspaceId_AccountId_JobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.JobId },
                    principalTable: "ArchiveJob",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DetailRecoveryRun_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "DetailRecoveryTarget",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                JobId = table.Column<long>(type: "INTEGER", nullable: false),
                ObservationId = table.Column<long>(type: "INTEGER", nullable: false),
                Outcome = table.Column<int>(type: "INTEGER", nullable: true),
                Detail = table.Column<string>(type: "TEXT", nullable: true),
                CheckedAt = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DetailRecoveryTarget", x => new { x.WorkspaceId, x.AccountId, x.JobId, x.ObservationId });
                table.ForeignKey(
                    name: "FK_DetailRecoveryTarget_DetailRecoveryRun_WorkspaceId_AccountId_JobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.JobId },
                    principalTable: "DetailRecoveryRun",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "JobId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DetailRecoveryTarget_MessageObservationRow_WorkspaceId_AccountId_ObservationId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.ObservationId },
                    principalTable: "MessageObservationRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_DetailRecoveryTarget_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DetailRecoveryTarget_WorkspaceId_AccountId_ObservationId_Outcome",
            table: "DetailRecoveryTarget",
            columns: new[] { "WorkspaceId", "AccountId", "ObservationId", "Outcome" });
        migrationBuilder.Sql("PRAGMA user_version = 14");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DetailRecoveryTarget");

        migrationBuilder.DropTable(
            name: "DetailRecoveryRun");
        migrationBuilder.Sql("PRAGMA user_version = 13");
    }
}
