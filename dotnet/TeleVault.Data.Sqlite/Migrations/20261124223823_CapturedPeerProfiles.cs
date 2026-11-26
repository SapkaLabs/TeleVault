using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124223823_CapturedPeerProfiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "TelegramBroadcast",
            table: "Peer",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TelegramParticipants",
            table: "Peer",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TelegramUsername",
            table: "Peer",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ArchivedPeerPhoto",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                SourcePhoto = table.Column<long>(type: "INTEGER", nullable: false),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Thumbnail = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedPeerPhoto", x => new { x.WorkspaceId, x.AccountId, x.PeerId, x.Id });
                table.ForeignKey(
                    name: "FK_ArchivedPeerPhoto_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedPeerPhoto_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ArchivedPeerProfile",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Bio = table.Column<string>(type: "TEXT", nullable: true),
                Participants = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedPeerProfile", x => new { x.WorkspaceId, x.AccountId, x.PeerId, x.Id });
                table.ForeignKey(
                    name: "FK_ArchivedPeerProfile_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedPeerProfile_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedPeerPhoto_WorkspaceId_AccountId_PeerId_SourcePhoto_Id",
            table: "ArchivedPeerPhoto",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "SourcePhoto", "Id" });
        migrationBuilder.Sql("PRAGMA user_version = 12");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ArchivedPeerPhoto");

        migrationBuilder.DropTable(
            name: "ArchivedPeerProfile");

        migrationBuilder.DropColumn(
            name: "TelegramBroadcast",
            table: "Peer");

        migrationBuilder.DropColumn(
            name: "TelegramParticipants",
            table: "Peer");

        migrationBuilder.DropColumn(
            name: "TelegramUsername",
            table: "Peer");
        migrationBuilder.Sql("PRAGMA user_version = 11");
    }
}
