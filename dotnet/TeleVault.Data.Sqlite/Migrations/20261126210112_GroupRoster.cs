using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261126210112_GroupRoster : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "LastKnownMembership",
            table: "GroupProfile",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<long>(
            name: "MembershipBatch",
            table: "GroupProfile",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<bool>(
            name: "SeenInMembership",
            table: "GroupProfile",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "GroupRosterState",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                GroupId = table.Column<long>(type: "INTEGER", nullable: false),
                Coverage = table.Column<int>(type: "INTEGER", nullable: false),
                Batch = table.Column<long>(type: "INTEGER", nullable: false),
                Version = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupRosterState", x => new { x.WorkspaceId, x.AccountId, x.GroupId });
                table.ForeignKey(
                    name: "FK_GroupRosterState_Peer_WorkspaceId_AccountId_GroupId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.GroupId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GroupRosterState_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql("PRAGMA user_version = 28");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 27");
        migrationBuilder.DropTable(
            name: "GroupRosterState");

        migrationBuilder.DropColumn(
            name: "LastKnownMembership",
            table: "GroupProfile");

        migrationBuilder.DropColumn(
            name: "MembershipBatch",
            table: "GroupProfile");

        migrationBuilder.DropColumn(
            name: "SeenInMembership",
            table: "GroupProfile");
    }
}
