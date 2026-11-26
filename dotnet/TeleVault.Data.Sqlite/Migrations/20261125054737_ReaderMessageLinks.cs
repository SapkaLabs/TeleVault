using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125054737_ReaderMessageLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ReaderLink",
            table: "Message",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Message_WorkspaceId_ReaderLink",
            table: "Message",
            columns: new[] { "WorkspaceId", "ReaderLink" },
            unique: true,
            filter: "\"ReaderLink\" IS NOT NULL");
        migrationBuilder.Sql("PRAGMA user_version = 20");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Message_WorkspaceId_ReaderLink",
            table: "Message");

        migrationBuilder.DropColumn(
            name: "ReaderLink",
            table: "Message");
        migrationBuilder.Sql("PRAGMA user_version = 19");
    }
}
