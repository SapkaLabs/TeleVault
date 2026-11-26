using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261125052303_CapturedReplyContext : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "ReplyPeer",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ReplyPeerKind",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReplyQuote",
            table: "MessageObservationRow",
            type: "TEXT",
            nullable: true);
        migrationBuilder.Sql("PRAGMA user_version = 19");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ReplyPeer",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "ReplyPeerKind",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "ReplyQuote",
            table: "MessageObservationRow");
        migrationBuilder.Sql("PRAGMA user_version = 18");
    }
}
