using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124211251_ViewerTranscripts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("PRAGMA user_version = 7;");
        migrationBuilder.CreateTable(
            name: "ArchivedTranscript",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                MediaId = table.Column<long>(type: "INTEGER", nullable: false),
                Delivery = table.Column<Guid>(type: "TEXT", nullable: false),
                State = table.Column<int>(type: "INTEGER", nullable: false),
                Source = table.Column<string>(type: "TEXT", nullable: false),
                Body = table.Column<string>(type: "TEXT", nullable: true),
                Language = table.Column<string>(type: "TEXT", nullable: true),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedTranscript", x => x.Id);
                table.ForeignKey(
                    name: "FK_ArchivedTranscript_MediaRevision_WorkspaceId_AccountId_MediaId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MediaId },
                    principalTable: "MediaRevision",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedTranscript_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedTranscript_WorkspaceId_AccountId_MediaId_Delivery",
            table: "ArchivedTranscript",
            columns: new[] { "WorkspaceId", "AccountId", "MediaId", "Delivery" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedTranscript_WorkspaceId_AccountId_MediaId_Id",
            table: "ArchivedTranscript",
            columns: new[] { "WorkspaceId", "AccountId", "MediaId", "Id" });
        migrationBuilder.Sql("""
            CREATE VIRTUAL TABLE ArchivedTranscriptIndex USING fts5(Body, content='ArchivedTranscript', content_rowid='Id');
            CREATE TRIGGER ArchivedTranscriptIndex_insert AFTER INSERT ON ArchivedTranscript BEGIN
                INSERT INTO ArchivedTranscriptIndex(rowid, Body) VALUES (new.Id, new.Body);
            END;
            CREATE TRIGGER ArchivedTranscriptIndex_remove AFTER DELETE ON ArchivedTranscript BEGIN
                INSERT INTO ArchivedTranscriptIndex(ArchivedTranscriptIndex, rowid, Body) VALUES ('delete', old.Id, old.Body);
            END;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            PRAGMA user_version = 6;
            DROP TRIGGER ArchivedTranscriptIndex_insert;
            DROP TRIGGER ArchivedTranscriptIndex_remove;
            DROP TABLE ArchivedTranscriptIndex;
            """);
        migrationBuilder.DropTable(
            name: "ArchivedTranscript");
    }
}
