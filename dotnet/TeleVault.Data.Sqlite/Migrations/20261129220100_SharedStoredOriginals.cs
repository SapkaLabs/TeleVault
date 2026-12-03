using Microsoft.EntityFrameworkCore.Migrations;

namespace TeleVault.Data.Sqlite.Migrations;

public sealed partial class SharedStoredOriginals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("ContentLength", "Blob", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<byte[]>("ContentSha256", "Blob", type: "BLOB", nullable: true);
        migrationBuilder.AddColumn<bool>("Canonical", "Blob", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<bool>("Retired", "Blob", type: "INTEGER", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<long>("VerificationRevision", "Blob", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<string>("PublishedStorageKey", "MediaAcquisition", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<byte[]>("PublishedDigest", "MediaAcquisition", type: "BLOB", nullable: true);
        migrationBuilder.CreateIndex("IX_Blob_WorkspaceId_AccountId_ContentLength_ContentSha256_Canonical", "Blob",
            ["WorkspaceId", "AccountId", "ContentLength", "ContentSha256", "Canonical"], unique: true);
        migrationBuilder.CreateIndex("IX_Blob_Retired_Id", "Blob", ["Retired", "Id"]);

        // Keep the acknowledgement tied to the exact originally published transfer. Legacy files
        // still use their existing manifests and receive a content identity only after byte verification.
        migrationBuilder.Sql("""
            UPDATE MediaAcquisition AS acquisition
            SET PublishedStorageKey = (
                SELECT StorageKey FROM Blob AS blob
                WHERE (blob.WorkspaceId, blob.AccountId, blob.Id) =
                    (acquisition.WorkspaceId, acquisition.AccountId, acquisition.BlobId)
            ), PublishedDigest = Digest
            WHERE PublishedAttemptId IS NOT NULL;

            PRAGMA user_version = 33;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Recovering separate physical originals requires a pre-upgrade backup.");
}
