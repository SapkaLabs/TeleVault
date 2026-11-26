using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261126163041_ArchiveMetadataRetention : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "InitialBackfillComplete",
            table: "Peer",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<long>(
            name: "LastRoutineReconciliationBucket",
            table: "Peer",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "HistoryPageLimit",
            table: "ArchiveJob",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "BatchCoverage",
            table: "AccountControl",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "CoverageBatchId",
            table: "AccountControl",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "HasKnownCaptureGap",
            table: "AccountControl",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);


        // Restore the durable summaries before pruning their historical inputs.
        migrationBuilder.Sql("""
            UPDATE AccountControl AS control
            SET HasKnownCaptureGap = EXISTS (
                    SELECT 1 FROM CoverageInterval AS notice
                    WHERE (notice.WorkspaceId, notice.AccountId) = (control.WorkspaceId, control.AccountId)
                      AND notice.Reason <> 1
                ),
                (CoverageBatchId, BatchCoverage) = (
                    SELECT notice.BatchId, notice.Reason FROM CoverageInterval AS notice
                    WHERE (notice.WorkspaceId, notice.AccountId) = (control.WorkspaceId, control.AccountId)
                      AND notice.BatchId IS NOT NULL
                    ORDER BY notice.Id DESC LIMIT 1
                );

            UPDATE Peer AS peer
            SET InitialBackfillComplete = EXISTS (
                    SELECT 1 FROM ArchiveJob AS work
                    WHERE (work.WorkspaceId, work.AccountId, work.PeerId) = (peer.WorkspaceId, peer.AccountId, peer.Id)
                      AND work.Kind = 4 AND work.Status = 7
                ),
                LastRoutineReconciliationBucket = (
                    SELECT MAX(CAST(substr(work.Target, instr(work.Target, ':interval:') + length(':interval:')) AS INTEGER))
                    FROM ArchiveJob AS work
                    WHERE (work.WorkspaceId, work.AccountId, work.PeerId) = (peer.WorkspaceId, peer.AccountId, peer.Id)
                      AND work.Kind = 2 AND work.Target GLOB 'chat:*:interval:[0-9]*'
                );
            """);

        // MediaAcquisition has no incoming foreign keys. Keep foreign keys enabled and copy the
        // publication acknowledgement in the transaction that records the migration.
        migrationBuilder.Sql("""
            CREATE TABLE MediaAcquisition_retention (
                WorkspaceId INTEGER NOT NULL,
                AccountId INTEGER NOT NULL,
                MediaId INTEGER NOT NULL,
                JobId INTEGER NOT NULL,
                BlobId INTEGER NOT NULL,
                Phase INTEGER NOT NULL,
                Received INTEGER NOT NULL,
                Checked INTEGER NOT NULL,
                Digest BLOB NOT NULL,
                Reserved INTEGER NOT NULL,
                Damaged INTEGER NOT NULL,
                RefreshedLocator BLOB,
                Preview INTEGER,
                VerifiedWidth INTEGER,
                VerifiedHeight INTEGER,
                DisplayAlt TEXT,
                AvailableAt INTEGER,
                PublishedAttemptId INTEGER,
                PublishedOwner TEXT,
                PublishedGeneration INTEGER,
                PublishedPolicyRevision INTEGER,
                PublishedControlRevision INTEGER,
                CONSTRAINT PK_MediaAcquisition PRIMARY KEY (WorkspaceId, AccountId, MediaId),
                CONSTRAINT FK_MediaAcquisition_Blob_WorkspaceId_AccountId_BlobId
                    FOREIGN KEY (WorkspaceId, AccountId, BlobId) REFERENCES Blob (WorkspaceId, AccountId, Id) ON DELETE RESTRICT,
                CONSTRAINT FK_MediaAcquisition_MediaRevision_WorkspaceId_AccountId_MediaId
                    FOREIGN KEY (WorkspaceId, AccountId, MediaId) REFERENCES MediaRevision (WorkspaceId, AccountId, Id) ON DELETE RESTRICT,
                CONSTRAINT FK_MediaAcquisition_TelegramAccount_WorkspaceId_AccountId
                    FOREIGN KEY (WorkspaceId, AccountId) REFERENCES TelegramAccount (WorkspaceId, AccountId) ON DELETE RESTRICT
            );

            INSERT INTO MediaAcquisition_retention (
                WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase, Received, Checked, Digest, Reserved, Damaged,
                RefreshedLocator, Preview, VerifiedWidth, VerifiedHeight, DisplayAlt, AvailableAt,
                PublishedAttemptId, PublishedOwner, PublishedGeneration, PublishedPolicyRevision, PublishedControlRevision
            )
            SELECT original.WorkspaceId, original.AccountId, original.MediaId, original.JobId, original.BlobId, original.Phase,
                   original.Received, original.Checked, original.Digest, original.Reserved, original.Damaged,
                   original.RefreshedLocator, original.Preview, original.VerifiedWidth, original.VerifiedHeight, original.DisplayAlt,
                   CASE WHEN original.Phase = 5 THEN work.LastSuccessAt END,
                   receipt.Id, receipt.Owner, receipt.Generation, receipt.PolicyRevision, receipt.ControlRevision
            FROM MediaAcquisition AS original
            LEFT JOIN ArchiveJob AS work
              ON (work.WorkspaceId, work.AccountId, work.Id) = (original.WorkspaceId, original.AccountId, original.JobId)
            LEFT JOIN JobAttempt AS receipt
              ON (receipt.WorkspaceId, receipt.AccountId, receipt.JobId) = (work.WorkspaceId, work.AccountId, work.Id)
             AND receipt.Id = (
                 SELECT attempt.Id FROM JobAttempt AS attempt
                 WHERE (attempt.WorkspaceId, attempt.AccountId, attempt.JobId) = (work.WorkspaceId, work.AccountId, work.Id)
                   AND attempt.Result = 1 AND original.Phase = 5
                 ORDER BY attempt.Id DESC LIMIT 1
             );

            DROP TABLE MediaAcquisition;
            ALTER TABLE MediaAcquisition_retention RENAME TO MediaAcquisition;
            CREATE INDEX IX_MediaAcquisition_WorkspaceId_AccountId_BlobId ON MediaAcquisition (WorkspaceId, AccountId, BlobId);
            CREATE UNIQUE INDEX IX_MediaAcquisition_WorkspaceId_JobId ON MediaAcquisition (WorkspaceId, JobId);
            """);

        migrationBuilder.Sql("""
            -- InputOutcome.Repeated = 5, ReaderProvenance.Reconciliation = 3.
            DELETE FROM CaptureInputRow AS input
            WHERE input.Outcome = 5 AND input.ProtectedEvidence IS NULL
              AND EXISTS (
                  SELECT 1 FROM CaptureBatch AS batch
                  WHERE (batch.WorkspaceId, batch.AccountId, batch.Id) = (input.WorkspaceId, input.AccountId, input.BatchId)
                    AND batch.Origin = 3
              )
              AND NOT EXISTS (
                  SELECT 1 FROM MessageObservationRow AS observation
                  WHERE (observation.WorkspaceId, observation.AccountId, observation.BatchId, observation.Ordinal) =
                        (input.WorkspaceId, input.AccountId, input.BatchId, input.Ordinal)
              );

            -- AttemptOutcome.Progress = 2.
            DELETE FROM JobAttempt WHERE Result = 2;

            PRAGMA user_version = 26;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restoring pruned archive bookkeeping requires a pre-upgrade backup.");
}
