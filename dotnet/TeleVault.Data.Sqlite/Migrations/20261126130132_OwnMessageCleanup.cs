using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261126130132_OwnMessageCleanup : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OwnMessageCleanupRow",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Chat = table.Column<long>(type: "INTEGER", nullable: false),
                Order = table.Column<long>(type: "INTEGER", nullable: false),
                HoldsCapture = table.Column<bool>(type: "INTEGER", nullable: false),
                State = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnMessageCleanupRow", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_OwnMessageCleanupRow_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OwnMessageCleanupRow_WorkspaceId_AccountId_HoldsCapture",
            table: "OwnMessageCleanupRow",
            columns: new[] { "WorkspaceId", "AccountId", "HoldsCapture" });
        migrationBuilder.Sql("PRAGMA user_version = 26");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OwnMessageCleanupRow");
        migrationBuilder.Sql("PRAGMA user_version = 25");
    }
}
