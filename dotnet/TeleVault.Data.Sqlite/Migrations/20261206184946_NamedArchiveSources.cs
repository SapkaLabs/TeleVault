using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public sealed partial class NamedArchiveSources : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Legacy client principals and topic checkpoints belong to the old per-source credential model.
        migrationBuilder.Sql("""
            DELETE FROM ArchiveTopic;
            DELETE FROM TelegramChatGrant WHERE EXISTS (
                SELECT 1 FROM ArchiveClientGrant AS grant
                WHERE grant.WorkspaceId = TelegramChatGrant.WorkspaceId AND grant.ReaderId = TelegramChatGrant.UserId
            );
            UPDATE WorkspaceMembership SET Active = 0, Revision = Revision + 1 WHERE EXISTS (
                SELECT 1 FROM ArchiveClientGrant AS grant
                WHERE grant.WorkspaceId = WorkspaceMembership.WorkspaceId AND grant.ReaderId = WorkspaceMembership.UserId
            );
            """);
        migrationBuilder.DropTable(
            name: "ArchiveClientGrant");

        migrationBuilder.CreateTable(
            name: "ArchiveMcpSettings",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                TokenId = table.Column<Guid>(type: "TEXT", nullable: false),
                TokenDigest = table.Column<string>(type: "TEXT", nullable: true),
                DefaultEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                DefaultRevision = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchiveMcpSettings", x => new { x.WorkspaceId, x.OwnerId });
                table.ForeignKey(
                    name: "FK_ArchiveMcpSettings_WorkspaceMembership_WorkspaceId_OwnerId",
                    columns: x => new { x.WorkspaceId, x.OwnerId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "NamedArchiveSource",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NamedArchiveSource", x => new { x.WorkspaceId, x.OwnerId, x.Id });
                table.ForeignKey(
                    name: "FK_NamedArchiveSource_WorkspaceMembership_WorkspaceId_OwnerId",
                    columns: x => new { x.WorkspaceId, x.OwnerId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ArchiveSourceChat",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchiveSourceChat", x => new { x.WorkspaceId, x.OwnerId, x.SourceId, x.AccountId, x.PeerId });
                table.ForeignKey(
                    name: "FK_ArchiveSourceChat_NamedArchiveSource_WorkspaceId_OwnerId_SourceId",
                    columns: x => new { x.WorkspaceId, x.OwnerId, x.SourceId },
                    principalTable: "NamedArchiveSource",
                    principalColumns: new[] { "WorkspaceId", "OwnerId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchiveSourceChat_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveMcpSettings_TokenDigest",
            table: "ArchiveMcpSettings",
            column: "TokenDigest",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveSourceChat_WorkspaceId_AccountId_PeerId",
            table: "ArchiveSourceChat",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });

        migrationBuilder.CreateIndex(
            name: "IX_NamedArchiveSource_WorkspaceId_OwnerId_NormalizedName",
            table: "NamedArchiveSource",
            columns: new[] { "WorkspaceId", "OwnerId", "NormalizedName" },
            unique: true);

        migrationBuilder.Sql("PRAGMA user_version = 38;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM ArchiveTopic;");
        migrationBuilder.DropTable(
            name: "ArchiveMcpSettings");

        migrationBuilder.DropTable(
            name: "ArchiveSourceChat");

        migrationBuilder.DropTable(
            name: "NamedArchiveSource");

        migrationBuilder.CreateTable(
            name: "ArchiveClientGrant",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                CredentialDigest = table.Column<string>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                NormalizedName = table.Column<string>(type: "TEXT", nullable: false),
                OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                ReaderId = table.Column<long>(type: "INTEGER", nullable: false),
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchiveClientGrant", x => x.Id);
                table.ForeignKey(
                    name: "FK_ArchiveClientGrant_WorkspaceMembership_WorkspaceId_OwnerId",
                    columns: x => new { x.WorkspaceId, x.OwnerId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchiveClientGrant_WorkspaceMembership_WorkspaceId_ReaderId",
                    columns: x => new { x.WorkspaceId, x.ReaderId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveClientGrant_CredentialDigest",
            table: "ArchiveClientGrant",
            column: "CredentialDigest",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveClientGrant_WorkspaceId_NormalizedName",
            table: "ArchiveClientGrant",
            columns: new[] { "WorkspaceId", "NormalizedName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveClientGrant_WorkspaceId_OwnerId",
            table: "ArchiveClientGrant",
            columns: new[] { "WorkspaceId", "OwnerId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveClientGrant_WorkspaceId_ReaderId",
            table: "ArchiveClientGrant",
            columns: new[] { "WorkspaceId", "ReaderId" });

        migrationBuilder.Sql("PRAGMA user_version = 37;");
    }
}
