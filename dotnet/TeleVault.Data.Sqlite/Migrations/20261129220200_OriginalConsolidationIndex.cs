using Microsoft.EntityFrameworkCore.Migrations;

namespace TeleVault.Data.Sqlite.Migrations;

public sealed partial class OriginalConsolidationIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex("IX_MediaAcquisition_DuplicateCandidates", "MediaAcquisition",
            ["WorkspaceId", "AccountId", "Received", "BlobId"], filter: "Phase = 5 AND Damaged = 0");
        migrationBuilder.Sql("PRAGMA user_version = 34;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_MediaAcquisition_DuplicateCandidates", "MediaAcquisition");
        migrationBuilder.Sql("PRAGMA user_version = 33;");
    }
}
