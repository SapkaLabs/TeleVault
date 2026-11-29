using Microsoft.EntityFrameworkCore.Migrations;

namespace TeleVault.Data.Sqlite.Migrations;

public sealed partial class MediaAcquisitionOutcomes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "SourceVariant", table: "MediaRevision", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>(name: "PriorIdenticalRevisionId", table: "MediaRevision", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<int>(name: "Outcome", table: "MediaAcquisition", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<long>(name: "OutcomeAt", table: "MediaAcquisition", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<long>(name: "WaitingPeerId", table: "MediaAcquisition", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<int>(name: "SourceFailures", table: "MediaAcquisition", type: "INTEGER", nullable: false, defaultValue: 0);

        migrationBuilder.CreateIndex(name: "IX_MediaAcquisition_AccessWait", table: "MediaAcquisition",
            columns: ["WorkspaceId", "AccountId", "Outcome", "WaitingPeerId", "MediaId"]);
        migrationBuilder.Sql("""
            -- HistoricalBytes alone cannot identify the archived revision's current source condition.
            UPDATE MediaAcquisition AS media
            SET Outcome = 13
            WHERE media.Phase = 1 AND EXISTS (
                SELECT 1 FROM ArchiveJob AS work
                WHERE (work.WorkspaceId, work.AccountId, work.Id) = (media.WorkspaceId, media.AccountId, media.JobId)
                  AND work.Kind = 3 AND work.Condition = 6
            );

            UPDATE ArchiveJob SET Condition = 13
            WHERE Kind = 3 AND Condition = 6;

            -- Schema 31 retained the failure count only on the job. Avoid resetting an existing retry budget.
            UPDATE MediaAcquisition AS media
            SET SourceFailures = COALESCE((
                SELECT work.Failures FROM ArchiveJob AS work
                WHERE (work.WorkspaceId, work.AccountId, work.Id) = (media.WorkspaceId, media.AccountId, media.JobId)
                  AND work.Kind = 3 AND work.Condition IS NULL
            ), 0)
            WHERE media.Phase = 1 AND media.Outcome IS NULL;

            PRAGMA user_version = 32;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restoring the previous source assessment requires a pre-upgrade backup.");
}
