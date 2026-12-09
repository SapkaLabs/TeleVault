using Microsoft.EntityFrameworkCore.Migrations;

namespace TeleVault.Data.Sqlite.Migrations;

public sealed partial class ArchiveClientGrants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("ArchiveConnectionId", "SecurityAuditEvent", "TEXT", nullable: true);
        migrationBuilder.CreateTable("ArchiveClientGrant", table => new
        {
            Id = table.Column<Guid>("TEXT", nullable: false),
            WorkspaceId = table.Column<long>("INTEGER", nullable: false),
            ReaderId = table.Column<long>("INTEGER", nullable: false),
            OwnerId = table.Column<long>("INTEGER", nullable: false),
            Name = table.Column<string>("TEXT", nullable: false),
            NormalizedName = table.Column<string>("TEXT", nullable: false),
            CredentialDigest = table.Column<string>("TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_ArchiveClientGrant", row => row.Id);
            table.ForeignKey("FK_ArchiveClientGrant_WorkspaceMembership_WorkspaceId_OwnerId",
                row => new { row.WorkspaceId, row.OwnerId }, "WorkspaceMembership", ["WorkspaceId", "UserId"],
                onDelete: ReferentialAction.Restrict);
            table.ForeignKey("FK_ArchiveClientGrant_WorkspaceMembership_WorkspaceId_ReaderId",
                row => new { row.WorkspaceId, row.ReaderId }, "WorkspaceMembership", ["WorkspaceId", "UserId"],
                onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_ArchiveClientGrant_CredentialDigest", "ArchiveClientGrant", "CredentialDigest", unique: true);
        migrationBuilder.CreateIndex("IX_ArchiveClientGrant_WorkspaceId_NormalizedName", "ArchiveClientGrant",
            ["WorkspaceId", "NormalizedName"], unique: true);
        migrationBuilder.CreateIndex("IX_ArchiveClientGrant_WorkspaceId_OwnerId", "ArchiveClientGrant", ["WorkspaceId", "OwnerId"]);
        migrationBuilder.CreateIndex("IX_ArchiveClientGrant_WorkspaceId_ReaderId", "ArchiveClientGrant", ["WorkspaceId", "ReaderId"]);
        migrationBuilder.Sql("PRAGMA user_version = 36;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM TelegramChatGrant WHERE EXISTS (
                SELECT 1 FROM ArchiveClientGrant AS grant
                WHERE grant.WorkspaceId = TelegramChatGrant.WorkspaceId AND grant.ReaderId = TelegramChatGrant.UserId
            );
            UPDATE WorkspaceMembership SET Active = 0 WHERE EXISTS (
                SELECT 1 FROM ArchiveClientGrant AS grant
                WHERE grant.WorkspaceId = WorkspaceMembership.WorkspaceId AND grant.ReaderId = WorkspaceMembership.UserId
            );
            """);
        migrationBuilder.DropTable("ArchiveClientGrant");
        migrationBuilder.DropColumn("ArchiveConnectionId", "SecurityAuditEvent");
        migrationBuilder.Sql("PRAGMA user_version = 35;");
    }
}
