using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Data;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

public sealed partial class SqliteArchiveMetadataTests
{
    [TestMethod]
    public void Schema31MediaUpgradeKeepsLegacyOutcomesAndExistingWorkSeparate()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);
        using (var connection = OpenDatabase(temporary))
        using (var predecessor = SqliteArchiveDatabase.Context(connection))
        {
            predecessor.Database.ExecuteSqlRaw("PRAGMA foreign_keys = 1");
            predecessor.GetService<IMigrator>().Migrate("20261127121858_ArchiveMetadataRetention");
            predecessor.Add(new ArchiveStore { Identity = temporary.Identity, LastId = 101 });
            predecessor.SaveChanges();
            predecessor.Database.ExecuteSqlRaw("""
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName)
                VALUES (1, 11, 'Synthetic account', 'synthetic account');
                INSERT INTO TelegramAccountGrant (WorkspaceId, AccountId, UserId) VALUES (1, 11, 1);
                INSERT INTO AccountControl (WorkspaceId, AccountId, Generation, Revision, PolicyRevision, SourceEnabled, Paused)
                VALUES (1, 11, 1, 0, 0, 1, 0);
                INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
                VALUES (1, 11, 21, 21, 2, 99, 'Synthetic chat', 'synthetic chat', 1);
                INSERT INTO CaptureBatch (WorkspaceId, AccountId, Id, Delivery, Generation, PolicyRevision, ControlRevision, Origin, ObservedAt)
                VALUES (1, 11, 41, '01112233-4455-6677-8899-AABBCCDDEEFF', 1, 0, 0, 1, 1898831267);
                INSERT INTO CaptureInputRow (WorkspaceId, AccountId, BatchId, Ordinal, Outcome) VALUES (1, 11, 41, 0, 1);
                INSERT INTO Message (WorkspaceId, AccountId, Id, PeerId, SourceId) VALUES (1, 11, 31, 21, 17);
                INSERT INTO MessageObservationRow (WorkspaceId, AccountId, Id, MessageId, BatchId, Ordinal, Disposition,
                    SourceIdentity, Deleted, Body)
                VALUES (1, 11, 51, 31, 41, 0, 1, X'01', 0, 'Synthetic attachments');
                INSERT INTO MediaRevision (WorkspaceId, AccountId, Id, ObservationId, Position, Kind, FileName, SourceId, ProtectedLocator, Thumbnail)
                VALUES (1, 11, 61, 51, 0, 1, 'legacy.jpg', 301, X'01', X'0203'),
                       (1, 11, 62, 51, 1, 2, 'retry.bin', 302, X'01', NULL),
                       (1, 11, 63, 51, 2, 2, 'verified.bin', 303, X'01', NULL);
                INSERT INTO ArchiveJob (WorkspaceId, AccountId, Id, Kind, Target, PeerId, MediaId, Status, Condition,
                    Progress, Failures, EligibleAt, Episode, LastSuccessAt)
                VALUES (1, 11, 71, 3, 'media:61', 21, 61, 6, 6, 0, 0, 0, 2, NULL),
                       (1, 11, 72, 3, 'media:62', 21, 62, 3, NULL, 8, 2, 1898831269, 4, NULL),
                       (1, 11, 73, 3, 'media:63', 21, 63, 7, NULL, 8, 0, 0, 2, 1898831269);
                INSERT INTO Blob (WorkspaceId, AccountId, Id, StorageKey)
                VALUES (1, 11, 81, '1123456789abcdef0123456789abcdef'),
                       (1, 11, 82, '2123456789abcdef0123456789abcdef'),
                       (1, 11, 83, '3123456789abcdef0123456789abcdef');
                INSERT INTO MediaAcquisition (WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase, Received,
                    Checked, Digest, Reserved, Damaged, AvailableAt, PublishedAttemptId)
                VALUES (1, 11, 61, 71, 81, 1, 0, 0, zeroblob(32), 0, 0, NULL, NULL),
                       (1, 11, 62, 72, 82, 1, 8, 0, zeroblob(32), 0, 0, NULL, NULL),
                       (1, 11, 63, 73, 83, 5, 8, 8, zeroblob(32), 0, 0, 1898831269, 91);
                """);
        }

        using var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false);
        using var inspect = OpenDatabase(temporary);
        Assert.AreEqual((long)SqliteArchiveDatabase.SchemaVersion, Scalar("PRAGMA user_version"));
        Assert.AreEqual("0203", Scalar("SELECT hex(Thumbnail) FROM MediaRevision WHERE Id = 61"));
        Assert.AreEqual(13L, Scalar("SELECT Outcome FROM MediaAcquisition WHERE MediaId = 61"));
        Assert.AreEqual(6L, Scalar("SELECT Status FROM ArchiveJob WHERE Id = 71"));
        Assert.AreEqual(2L, Scalar("SELECT SourceFailures FROM MediaAcquisition WHERE MediaId = 62"));
        Assert.AreEqual(1898831269L, Scalar("SELECT EligibleAt FROM ArchiveJob WHERE Id = 72"));
        Assert.AreEqual(91L, Scalar("SELECT PublishedAttemptId FROM MediaAcquisition WHERE MediaId = 63"));
        Assert.AreEqual(5L, Scalar("SELECT Phase FROM MediaAcquisition WHERE MediaId = 63"));
        Assert.AreEqual(0L, Scalar("SELECT count(*) FROM pragma_foreign_key_check"));
        using (var plan = inspect.CreateCommand())
        {
            plan.CommandText = """
                EXPLAIN QUERY PLAN SELECT JobId FROM MediaAcquisition
                WHERE WorkspaceId = 1 AND AccountId = 11 AND Outcome = 10 AND WaitingPeerId = 21
                ORDER BY MediaId LIMIT 64;
                """;
            using var rows = plan.ExecuteReader();
            Assert.IsTrue(rows.Read());
            StringAssert.Contains(rows.GetString(3), "IX_MediaAcquisition_AccessWait");
        }

        Assert.AreEqual(RetryArchiveJob.Accepted, archive.RetryJob(1, 71));
        Assert.AreEqual(1L, Scalar("SELECT Status FROM ArchiveJob WHERE Id = 71"));
        Assert.AreEqual(3L, Scalar("SELECT Status FROM ArchiveJob WHERE Id = 72"));

        object? Scalar(string sql)
        {
            using var command = inspect.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
    }
}
