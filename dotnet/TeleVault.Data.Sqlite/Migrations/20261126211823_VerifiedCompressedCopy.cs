using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261126211823_VerifiedCompressedCopy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ArchivedCompressedCopy",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                MediaId = table.Column<long>(type: "INTEGER", nullable: false),
                Delivery = table.Column<Guid>(type: "TEXT", nullable: false),
                InputBytes = table.Column<long>(type: "INTEGER", nullable: false),
                OutputBytes = table.Column<long>(type: "INTEGER", nullable: false),
                VerifiedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Content = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedCompressedCopy", x => new { x.WorkspaceId, x.AccountId, x.MediaId });
                table.ForeignKey(
                    name: "FK_ArchivedCompressedCopy_MediaRevision_WorkspaceId_AccountId_MediaId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MediaId },
                    principalTable: "MediaRevision",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedCompressedCopy_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql("PRAGMA user_version = 30;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ArchivedCompressedCopy");
        migrationBuilder.Sql("PRAGMA user_version = 29;");
    }
}
