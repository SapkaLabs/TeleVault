using Microsoft.EntityFrameworkCore.Migrations;

namespace TeleVault.Data.Sqlite.Migrations;

public sealed partial class StartupOriginalConsolidation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("OriginalConsolidationThrough", "AccountControl", "INTEGER", nullable: true);
        migrationBuilder.AddColumn<bool>("OriginalConsolidationDeferred", "Blob", "INTEGER", nullable: false, defaultValue: false);
        migrationBuilder.CreateIndex("IX_Blob_OriginalConsolidationDeferred", "Blob", ["WorkspaceId", "AccountId", "Id"],
            filter: "OriginalConsolidationDeferred");
        // Available = 5. The cursor bounds the work to files that existed at upgrade time.
        migrationBuilder.Sql("""
            UPDATE AccountControl AS account
            SET OriginalConsolidationThrough = (
                SELECT MAX(blob.Id) FROM Blob AS blob
                WHERE (blob.WorkspaceId, blob.AccountId) = (account.WorkspaceId, account.AccountId)
                    AND blob.Retired = 0
                    AND EXISTS (
                        SELECT 1 FROM MediaAcquisition AS original
                        WHERE (original.WorkspaceId, original.AccountId, original.BlobId) =
                            (blob.WorkspaceId, blob.AccountId, blob.Id)
                            AND original.Phase = 5 AND original.Damaged = 0
                    )
            );
            """);
        migrationBuilder.Sql("PRAGMA user_version = 35;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("OriginalConsolidationThrough", "AccountControl");
        migrationBuilder.DropIndex("IX_Blob_OriginalConsolidationDeferred", "Blob");
        migrationBuilder.DropColumn("OriginalConsolidationDeferred", "Blob");
        migrationBuilder.Sql("PRAGMA user_version = 34;");
    }
}
