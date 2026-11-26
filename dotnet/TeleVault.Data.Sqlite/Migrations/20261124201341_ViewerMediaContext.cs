using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124201341_ViewerMediaContext : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
            migrationBuilder.Sql("PRAGMA user_version = 4;");
        migrationBuilder.AddColumn<long>(
            name: "Album",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ForwardKind",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "ForwardPeer",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "ForwardPost",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "Forwarded",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "DisplayKind",
            table: "MediaRevision",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "DurationSeconds",
            table: "MediaRevision",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Height",
            table: "MediaRevision",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Width",
            table: "MediaRevision",
            type: "INTEGER",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
            migrationBuilder.Sql("PRAGMA user_version = 3;");
        migrationBuilder.DropColumn(
            name: "Album",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "ForwardKind",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "ForwardPeer",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "ForwardPost",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "Forwarded",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "DisplayKind",
            table: "MediaRevision");

        migrationBuilder.DropColumn(
            name: "DurationSeconds",
            table: "MediaRevision");

        migrationBuilder.DropColumn(
            name: "Height",
            table: "MediaRevision");

        migrationBuilder.DropColumn(
            name: "Width",
            table: "MediaRevision");
    }
}
