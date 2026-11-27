using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261126205246_GroupMessageProfiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "GroupProfile",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                GroupId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                SeenInMessages = table.Column<bool>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: true),
                Username = table.Column<string>(type: "TEXT", nullable: true),
                Bio = table.Column<string>(type: "TEXT", nullable: true),
                PhotoId = table.Column<long>(type: "INTEGER", nullable: true),
                Thumbnail = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupProfile", x => new { x.WorkspaceId, x.AccountId, x.GroupId, x.UserId });
                table.ForeignKey(
                    name: "FK_GroupProfile_Peer_WorkspaceId_AccountId_GroupId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.GroupId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_GroupProfile_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql("PRAGMA user_version = 27");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "GroupProfile");
        migrationBuilder.Sql("PRAGMA user_version = 26");
    }
}
