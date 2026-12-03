using Microsoft.EntityFrameworkCore.Migrations;

namespace TeleVault.Data.Sqlite.Migrations;

public sealed partial class ArchiveTopics : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("ArchiveTopic", table => new
        {
            WorkspaceId = table.Column<long>("INTEGER", nullable: false),
            OwnerId = table.Column<long>("INTEGER", nullable: false),
            Id = table.Column<Guid>("TEXT", nullable: false),
            Name = table.Column<string>("TEXT", nullable: false),
            Connections = table.Column<string>("TEXT", nullable: false),
            Delivered = table.Column<string>("TEXT", nullable: false),
            Confirmations = table.Column<string>("TEXT", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_ArchiveTopic", row => new { row.WorkspaceId, row.OwnerId, row.Id });
            table.ForeignKey("FK_ArchiveTopic_WorkspaceMembership_WorkspaceId_OwnerId",
                row => new { row.WorkspaceId, row.OwnerId }, "WorkspaceMembership", ["WorkspaceId", "UserId"],
                onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex("IX_MessageObservationRow_WorkspaceId_Id", "MessageObservationRow", ["WorkspaceId", "Id"]);
        migrationBuilder.Sql("PRAGMA user_version = 37;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_MessageObservationRow_WorkspaceId_Id", "MessageObservationRow");
        migrationBuilder.DropTable("ArchiveTopic");
        migrationBuilder.Sql("PRAGMA user_version = 36;");
    }
}
