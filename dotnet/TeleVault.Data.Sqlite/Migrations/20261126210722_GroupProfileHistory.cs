using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261126210722_GroupProfileHistory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "MembershipEffectiveAt",
            table: "GroupProfile",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<bool>(
            name: "ProfileHistoryStarted",
            table: "GroupProfile",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "GroupProfileChange",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                GroupId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: false),
                SourceAt = table.Column<long>(type: "INTEGER", nullable: true),
                Evidence = table.Column<int>(type: "INTEGER", nullable: false),
                Membership = table.Column<int>(type: "INTEGER", nullable: true),
                Name = table.Column<string>(type: "TEXT", nullable: true),
                Username = table.Column<string>(type: "TEXT", nullable: true),
                Bio = table.Column<string>(type: "TEXT", nullable: true),
                Thumbnail = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupProfileChange", x => new { x.WorkspaceId, x.AccountId, x.GroupId, x.UserId, x.Id });
                table.ForeignKey(
                    name: "FK_GroupProfileChange_GroupProfile_WorkspaceId_AccountId_GroupId_UserId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.GroupId, x.UserId },
                    principalTable: "GroupProfile",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "GroupId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GroupProfileChange_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql("PRAGMA user_version = 29");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 28");
        migrationBuilder.DropTable(
            name: "GroupProfileChange");

        migrationBuilder.DropColumn(
            name: "MembershipEffectiveAt",
            table: "GroupProfile");

        migrationBuilder.DropColumn(
            name: "ProfileHistoryStarted",
            table: "GroupProfile");
    }
}
