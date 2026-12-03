using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Data;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class SqliteArchiveMetadataTests
{
    private const string RetentionPredecessor = "20261126211823_VerifiedCompressedCopy";
    private const string RetentionMigration = "20261127121858_ArchiveMetadataRetention";
    private const string PublishedOwner = "11112233-4455-6677-8899-AABBCCDDEEFF";
    private static readonly AccountArchive RetentionAccount = new(1, 11);
    private static readonly AccountArchive OtherRetentionAccount = new(1, 12);
    private static readonly LiveCaptureAuthority RetentionAuthority = new(RetentionAccount, 1, 0, 0);
    private static readonly MediaRevisionId RetainedMedia = new(61);
    private static readonly ReaderAnchor RetainedAnchor = new(21, 17);
    private static readonly MediaObjectKey RetainedKey = new("11111111111111111111111111111111");
    // PCM WAV with two silent mono samples at 8 kHz.
    private static readonly byte[] RetainedBytes = Convert.FromHexString(
        "524946462800000057415645666D74201000000001000100401F0000803E000002001000646174610400000000000000");
    private static readonly MediaChunk RetainedChunk = MediaChunk.FromBytes(0, RetainedBytes);
    private static readonly MediaManifest RetainedManifest = new(RetainedKey, RetainedBytes.Length, [RetainedChunk]);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ExistingArchiveRetentionDrainsInBatchesAndPreservesReaderAndCaptureContracts()
    {
        using var fixture = new TemporaryArchive();
        SeedRetentionPredecessor(fixture);
        AssertRetentionLedger(fixture, 30, RetentionPredecessor);
        var historicalState = RetainedSqlFacts(fixture);
        var before = MeasureRetention(fixture, "before upgrade");
        Assert.AreEqual(new RetentionCounts(1, 6, 1030, 1, 1, 3, 2, 4, 3, 7), before);

        using (var archive = SqliteArchiveDatabase.Open(fixture.Root, fixture.Identity, create: false))
        {
            AssertRetentionLedger(fixture, 31, RetentionMigration, allowLater: true);
            var upgraded = MeasureRetention(fixture, "immediately after upgrade");
            Assert.AreEqual(before with { EligibleInputs = 0, ProgressAttempts = 0 }, upgraded);
            CollectionAssert.AreEqual(historicalState, RetainedSqlFacts(fixture));
            AssertRetainedReaderState(archive, fixture);
            ReportRetentionPlans(fixture);

            archive.MaintainArchiveRetention(coveragePerAccount: 3, coverageOverall: 5);
            var first = MeasureRetention(fixture, "after sweep one");
            Assert.AreEqual(upgraded with
            {
                FinishedJobs = 6, CompletedAttempts = 0, FirstCoverage = 2, SecondCoverage = 3, OverallCoverage = 5,
            }, first);
            archive.MaintainArchiveRetention(coveragePerAccount: 3, coverageOverall: 5);
            var drained = MeasureRetention(fixture, "after draining eligible work");
            Assert.AreEqual(first with { FinishedJobs = 0 }, drained);

            archive.MaintainArchiveRetention(coveragePerAccount: 3, coverageOverall: 5);
            Assert.AreEqual(drained, MeasureRetention(fixture, "after extra sweep"));
            CollectionAssert.AreEqual(historicalState, RetainedSqlFacts(fixture));
            AssertRetainedReaderState(archive, fixture);
            AssertRetentionIntegrity(fixture);
        }

        // Mimic losing the worker after a backfill page and restarting from the recorded cursor.
        using var reopened = SqliteArchiveDatabase.Open(fixture.Root, fixture.Identity, create: false);
        reopened.RecoverBulkWork(OtherRetentionAccount);
        var retry = reopened.ReadArchiveJobs(1, OtherRetentionAccount.AccountId, 0).Single();
        Assert.AreEqual(ArchiveJobStatus.RetryScheduled, retry.Status);
        Assert.AreEqual(4, retry.Progress);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        TelegramHistoryClaim? resumed;
        do
        {
            resumed = reopened.TryClaimTelegramHistory(new(OtherRetentionAccount, 1, 0, 0));
            if (resumed is null)
                await Task.Delay(100, timeout.Token);
        }
        while (resumed is null);
        Assert.IsTrue(resumed.Backfill);
        Assert.AreEqual(72L, resumed.Job);
        Assert.AreEqual(10, resumed.Request.Before);
        Assert.AreEqual(40, resumed.Request.UpperBound);
        Assert.IsTrue(reopened.TryCommitTelegramHistory(resumed, new(resumed.Request, 0, 40, [])));

        Assert.IsNull(reopened.TryClaimTelegramHistory(RetentionAuthority));
        var coverage = reopened.ReadTelegramCaptureHealth(RetentionAccount);
        Assert.AreEqual(("receiving", true), coverage);

        // The complete media job and attempts are gone, but its exact acknowledgement is durable.
        var receipt = new MediaPublication(RetentionAccount, RetainedMedia, 62, 66,
            Guid.Parse(PublishedOwner).ToString("N"), 1, 0, 0);
        Assert.IsTrue(reopened.TryAttachPublishedOriginal(receipt, RetainedManifest));
        Assert.IsFalse(reopened.TryAttachPublishedOriginal(receipt with { AttemptId = 65 }, RetainedManifest));

        var repeated = new MessageObservation(new(TelegramPeerKind.Channel, 99), 17, null, [2],
            new PresentMessage("retained revised synthetic", []));
        for (int scan = 0; scan < 2; scan++)
        {
            reopened.MarkTelegramCaptureInterrupted(RetentionAuthority);
            var resume = reopened.ReadLiveResume(RetentionAccount);
            Assert.AreEqual(CaptureCommit.Committed, reopened.CommitLive(new(RetentionAuthority, resume.Receipt, Guid.NewGuid(),
                new EligibleCheckpoint([0x11, 0x22], [0x33]), [])));
            var reconciliation = reopened.TryClaimTelegramHistory(RetentionAuthority);
            Assert.IsNotNull(reconciliation);
            Assert.IsFalse(reconciliation.Backfill);
            Assert.IsTrue(reopened.TryCommitTelegramHistory(reconciliation, new(reconciliation.Request, 17, 17, [repeated])));
            var end = reopened.TryClaimTelegramHistory(RetentionAuthority);
            Assert.IsNotNull(end);
            Assert.IsTrue(reopened.TryCommitTelegramHistory(end, new(end.Request, 0, 17, [])));
        }
        using (var inspect = OpenDatabase(fixture))
            Assert.AreEqual(6L, Scalar(inspect, "SELECT COUNT(*) FROM CaptureInputRow"));
        Assert.AreEqual(2, reopened.ReadReaderHistory(RetentionAccount, RetainedAnchor, null).Revisions.Count);

        // A bounced repair must find the retained object after its download queue entry has expired.
        reopened.MarkOriginalDamaged(RetentionAccount, RetainedMedia);
        Assert.IsNull(reopened.ReadReaderOriginal(RetentionAccount, RetainedMedia, RetainedAnchor));
        var repair = reopened.FindOriginalForRepair(RetentionAccount, RetainedAnchor, RetainedMedia);
        Assert.IsNotNull(repair);
        Assert.AreEqual(RetainedKey, repair.Key);
        Assert.IsTrue(reopened.RecordOriginalCheck(RetentionAccount, RetainedMedia, repair, new(null, null, OriginalPreviewType.Wav), false));
        AssertPlayableOriginal(reopened, fixture);
        AssertRetentionIntegrity(fixture);
    }

    [TestMethod]
    public void InterruptedRetentionUpgradeRollsBackAndThePredecessorBackupCanBeRestored()
    {
        using var fixture = new TemporaryArchive();
        using var restored = new TemporaryArchive();
        SeedRetentionPredecessor(fixture);
        var before = RetainedSqlFacts(fixture);
        using (var connection = OpenDatabase(fixture))
        using (var backup = OpenDatabase(restored))
        {
            connection.BackupDatabase(backup);
            Execute(connection, """
                CREATE TRIGGER synthetic_retention_interrupt BEFORE DELETE ON CaptureInputRow
                WHEN OLD.BatchId = 41 AND OLD.Ordinal = 1
                BEGIN SELECT RAISE(ABORT, 'synthetic migration interruption'); END;
                """);
        }
        File.Copy(Path.Combine(fixture.Root, "store.id"), Path.Combine(restored.Root, "store.id"));
        Directory.CreateDirectory(Path.GetDirectoryName(RetainedPath(restored))!);
        File.Copy(RetainedPath(fixture), RetainedPath(restored));

        Assert.ThrowsExactly<SqliteException>(() => SqliteArchiveDatabase.Open(fixture.Root, fixture.Identity, create: false));
        AssertRetentionLedger(fixture, 30, RetentionPredecessor);
        AssertRetentionLedger(restored, 30, RetentionPredecessor);
        CollectionAssert.AreEqual(before, RetainedSqlFacts(fixture));
        CollectionAssert.AreEqual(before, RetainedSqlFacts(restored));
        AssertRetentionIntegrity(fixture);
        AssertRetentionIntegrity(restored);

        using (var connection = OpenDatabase(fixture))
            Execute(connection, "DROP TRIGGER synthetic_retention_interrupt");
        using var retry = SqliteArchiveDatabase.Open(fixture.Root, fixture.Identity, create: false);
        using var upgradedBackup = SqliteArchiveDatabase.Open(restored.Root, restored.Identity, create: false);
        retry.MaintainArchiveRetention(3, 5);
        upgradedBackup.MaintainArchiveRetention(3, 5);
        Assert.AreEqual(MeasureRetention(fixture, "retried archive"), MeasureRetention(restored, "restored archive"));
        AssertRetainedReaderState(retry, fixture);
        AssertRetainedReaderState(upgradedBackup, restored);
        AssertRetentionIntegrity(fixture);
        AssertRetentionIntegrity(restored);
    }

    [TestMethod]
    public async Task PeriodicRetentionResumesAfterAFailedSweepWithoutDroppingProtectedWork()
    {
        using var fixture = new TemporaryArchive();
        SeedRetentionPredecessor(fixture);
        var mount = SqliteArchiveDatabase.Mount(fixture.Root, fixture.Identity, create: false);
        using var archive = new ArchiveOperations(mount, fixture.Identity);
        using var connection = OpenDatabase(fixture);
        var failedSweep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mount.Write(db =>
        {
            ((SqliteConnection)db.Database.GetDbConnection()).CreateFunction("synthetic_sweep_failed", () =>
            {
                failedSweep.TrySetResult();
                return 0;
            });
            return true;
        });
        Execute(connection, """
            CREATE TRIGGER synthetic_busy_sweep BEFORE DELETE ON ArchiveJob
            WHEN OLD.Id = 62
            BEGIN
                SELECT synthetic_sweep_failed();
                SELECT RAISE(ABORT, 'synthetic sweep interruption');
            END;
            """);

        using var maintenance = new ArchiveRetentionMaintenance(archive, 3, 5, TimeSpan.FromMilliseconds(50));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await maintenance.StartAsync(timeout.Token);
        try
        {
            await failedSweep.Task.WaitAsync(timeout.Token);
            Assert.AreEqual(7L, Scalar(connection, "SELECT count(*) FROM CoverageInterval"));
            Assert.AreEqual(1030L, Scalar(connection, "SELECT count(*) FROM ArchiveJob WHERE Status = 7"));
            Execute(connection, "DROP TRIGGER synthetic_busy_sweep");
            while ((long)Scalar(connection, "SELECT count(*) FROM ArchiveJob WHERE Status = 7")! > 0)
                await Task.Delay(50, timeout.Token);
            Assert.AreEqual(5L, Scalar(connection, "SELECT count(*) FROM CoverageInterval"));
            Assert.AreEqual(1L, Scalar(connection, "SELECT count(*) FROM ArchiveJob WHERE Id = 72 AND Status = 2"));
        }
        finally
        {
            await maintenance.StopAsync(CancellationToken.None);
        }
        AssertRetentionIntegrity(fixture);
    }

    private static void SeedRetentionPredecessor(TemporaryArchive fixture)
    {
        File.WriteAllText(Path.Combine(fixture.Root, "store.id"), fixture.Identity.Value);
        Directory.CreateDirectory(Path.GetDirectoryName(RetainedPath(fixture))!);
        File.WriteAllBytes(RetainedPath(fixture), RetainedBytes);
        using var connection = OpenDatabase(fixture);
        using var db = SqliteArchiveDatabase.Context(connection);
        db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = 1");
        db.GetService<IMigrator>().Migrate(RetentionPredecessor);
        db.Add(new ArchiveStore { Identity = fixture.Identity, LastId = 10_000 });
        db.SaveChanges();
        db.Database.ExecuteSql($"""
            -- Schema 30 encodings used below: input 1 captured / 4 unresolved / 5 repeated.
            -- Job 2 reconciliation / 3 media / 4 backfill; state 2 running / 7 complete.
            -- Attempt 1 complete / 2 progress; media phase 5 available; original preview 3 WAV.
            INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName)
            VALUES (1, 11, 'Synthetic first', 'synthetic first'), (1, 12, 'Synthetic second', 'synthetic second');
            INSERT INTO AccountControl (WorkspaceId, AccountId, Generation, Revision, PolicyRevision, SourceEnabled, Paused)
            VALUES (1, 11, 1, 0, 0, 1, 0), (1, 12, 1, 0, 0, 1, 0);
            INSERT INTO CapturePolicy (WorkspaceId, AccountId, Desired, Applied) VALUES (1, 11, 0, 0), (1, 12, 0, 0);
            INSERT INTO ApplicationUser (Id) VALUES (2);
            INSERT INTO WorkspaceMembership (WorkspaceId, UserId, Role, Revision, Active) VALUES (1, 2, 3, 0, 1);
            INSERT INTO TelegramAccountGrant (WorkspaceId, AccountId, UserId) VALUES (1, 11, 1), (1, 12, 1);
            INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
            VALUES (1, 11, 21, 21, 3, 99, 'Synthetic chat', 'synthetic chat', 1),
                   (1, 12, 22, 22, 3, 99, 'Other synthetic chat', 'other synthetic chat', 1);
            INSERT INTO TelegramChatGrant (WorkspaceId, UserId, AccountId, PeerId) VALUES (1, 2, 11, 21);
            INSERT INTO SourceCheckpoint (WorkspaceId, AccountId, Receipt, Position, ProtectedPeers, Connection, Generation)
            VALUES (1, 11, 7, X'1122', X'33', 2, 1), (1, 12, 3, X'44', X'', 3, 1);
            INSERT INTO CaptureBatch (WorkspaceId, AccountId, Id, Delivery, Receipt, Generation, PolicyRevision, ControlRevision, Origin, ObservedAt)
            VALUES (1, 11, 41, '01112233-4455-6677-8899-AABBCCDDEEFF', NULL, 1, 0, 0, 3, 1898831267),
                   (1, 11, 42, '21112233-4455-6677-8899-AABBCCDDEEFF', 7, 1, 0, 0, 1, 1898831268),
                   (1, 12, 44, '31112233-4455-6677-8899-AABBCCDDEEFF', 3, 1, 0, 0, 1, 1898831268);
            INSERT INTO CaptureInputRow (WorkspaceId, AccountId, BatchId, Ordinal, Outcome, ProtectedEvidence)
            VALUES (1, 11, 41, 0, 5, NULL), (1, 11, 41, 1, 5, NULL), (1, 11, 41, 2, 5, X'01'),
                   (1, 11, 41, 3, 1, NULL), (1, 11, 42, 0, 5, NULL), (1, 11, 42, 1, 4, X'02'),
                   (1, 12, 44, 0, 1, NULL);
            INSERT INTO CoverageInterval (WorkspaceId, AccountId, Id, BatchId, At, Reason)
            VALUES (1, 11, 81, 42, 1898831268, 3), (1, 11, 82, NULL, 1898831269, 1), (1, 11, 83, NULL, 1898831270, 1),
                   (1, 11, 84, NULL, 1898831271, 1), (1, 12, 85, 44, 1898831268, 2), (1, 12, 86, NULL, 1898831269, 1),
                   (1, 12, 87, NULL, 1898831270, 1);
            INSERT INTO Message (WorkspaceId, AccountId, Id, PeerId, SourceId) VALUES (1, 11, 31, 21, 17), (1, 12, 32, 22, 17);
            INSERT INTO MessageObservationRow (WorkspaceId, AccountId, Id, MessageId, BatchId, Ordinal, Disposition,
                SourceIdentity, Deleted, Body)
            VALUES (1, 11, 50, 31, 41, 0, 2, X'01', 0, 'retained first synthetic'),
                   (1, 11, 51, 31, 41, 3, 1, X'02', 0, 'retained revised synthetic'),
                   (1, 12, 52, 32, 44, 0, 1, X'03', 0, 'retained private synthetic');
            INSERT INTO CurrentConversation (WorkspaceId, AccountId, MessageId, ObservationId, PeerId, SourceId)
            VALUES (1, 11, 31, 51, 21, 17), (1, 12, 32, 52, 22, 17);
            INSERT INTO SearchDocument (WorkspaceId, AccountId, Id, MessageId, ObservationId, PeerId, SourceId, Body, Deleted)
            VALUES (1, 11, 31, 31, 51, 21, 17, 'retained revised synthetic', 0),
                   (1, 12, 32, 32, 52, 22, 17, 'retained private synthetic', 0);
            UPDATE CaptureInputRow SET RepeatedObservationId = 50 WHERE BatchId = 41 AND Ordinal = 2;
            INSERT INTO MediaRevision (WorkspaceId, AccountId, Id, ObservationId, Position, Kind, FileName, Length, Mime)
            VALUES (1, 11, 61, 51, 0, 2, 'synthetic.wav', {RetainedBytes.Length}, 'audio/wav');
            INSERT INTO ArchiveJob (WorkspaceId, AccountId, Id, Kind, Target, PeerId, MediaId, Status, Progress,
                Failures, EligibleAt, Episode, LastSuccessAt, AttemptId)
            VALUES (1, 11, 62, 3, 'media:61', 21, 61, 7, {RetainedBytes.Length}, 0, 0, 2, 1898831269, NULL),
                   (1, 11, 63, 4, 'chat:21', 21, NULL, 7, 4, 0, 0, 1, 1898831269, NULL),
                   (1, 12, 72, 4, 'chat:22', 22, NULL, 2, 4, 0, 0, 2, 1898831269, 74);
            INSERT INTO BackfillCursor (WorkspaceId, AccountId, JobId, NextBefore, UpperBound)
            VALUES (1, 11, 63, 0, 40), (1, 12, 72, 10, 40);
            WITH RECURSIVE counter(n) AS (SELECT 1000 UNION ALL SELECT n + 1 FROM counter WHERE n < 2027)
            INSERT INTO ArchiveJob (WorkspaceId, AccountId, Id, Kind, Target, PeerId, Status, Progress, Failures, EligibleAt, Episode)
            SELECT 1, 11, n, 2, 'chat:21:interval:' || n, 21, 7, 1, 0, 0, 1 FROM counter;
            INSERT INTO JobAttempt (WorkspaceId, AccountId, JobId, Id, Owner, Generation, PolicyRevision,
                ControlRevision, Episode, ExpiresAt, Result)
            VALUES (1, 11, 62, 65, {PublishedOwner}, 1, 0, 0, 1, 1898831269, 2),
                   (1, 11, 62, 66, {PublishedOwner}, 1, 0, 0, 2, 1898831269, 1),
                   (1, 11, 63, 67, {PublishedOwner}, 1, 0, 0, 1, 1898831269, 1),
                   (1, 12, 72, 73, {PublishedOwner}, 1, 0, 0, 1, 1898831269, 2),
                   (1, 12, 72, 74, {PublishedOwner}, 1, 0, 0, 2, 1898831269, NULL),
                   (1, 12, 72, 75, {PublishedOwner}, 1, 0, 0, 1, 1898831269, 2);
            INSERT INTO Blob (WorkspaceId, AccountId, Id, StorageKey) VALUES (1, 11, 70, {RetainedKey.Value});
            INSERT INTO VerifiedChunk (WorkspaceId, AccountId, BlobId, Offset, Length, Digest)
            VALUES (1, 11, 70, 0, {RetainedBytes.Length}, {RetainedChunk.Sha256.ToArray()});
            INSERT INTO MediaAcquisition (WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase, Received, Checked, Digest, Reserved, Damaged, Preview)
            VALUES (1, 11, 61, 62, 70, 5, {RetainedBytes.Length}, {RetainedBytes.Length}, {RetainedManifest.Digest.ToArray()}, 0, 0, 3);
            UPDATE BrowserStream SET HighWater = 4, Floor = 2 WHERE WorkspaceId = 1;
            INSERT INTO BrowserNotification (WorkspaceId, Id, AccountId, Resource, CommittedAt, AffectsAllChats)
            VALUES (1, 3, 11, 1, unixepoch(), 0), (1, 4, 12, 1, unixepoch(), 0);
            INSERT INTO BrowserNotificationChat (WorkspaceId, NotificationId, AccountId, PeerId)
            VALUES (1, 3, 11, 21), (1, 4, 12, 22);
            """);
    }

    private static void AssertRetentionLedger(TemporaryArchive fixture, long version, string migration, bool allowLater = false)
    {
        using var connection = OpenDatabase(fixture);
        using var db = SqliteArchiveDatabase.Context(connection);
        var applied = db.Database.GetAppliedMigrations().ToArray();
        var expected = db.Database.GetMigrations().Take(applied.Length).ToArray();
        CollectionAssert.AreEqual(expected, applied);
        Assert.AreEqual(migration, applied[checked((int)version - 1)]);
        Assert.AreEqual((long)applied.Length, Scalar(connection, "PRAGMA user_version"));
        if (!allowLater)
            Assert.AreEqual(version, (long)applied.Length);
    }

    private static void AssertRetainedReaderState(IArchiveMetadata archive, TemporaryArchive fixture)
    {
        var latest = archive.ReadReaderTimeline(RetentionAccount, 21, new(ReaderTimelinePage.Latest), applicationUser: 2).Rows.Single();
        Assert.AreEqual("retained revised synthetic", latest.Text);
        Assert.AreEqual(ReaderMediaAvailability.Available, latest.Media.Single().State);
        var revisions = archive.ReadReaderHistory(RetentionAccount, RetainedAnchor, null).Revisions.OrderBy(revision => revision.Id).ToArray();
        CollectionAssert.AreEqual(new[] { "retained first synthetic", latest.Text }, revisions.Select(revision => revision.Text).ToArray());
        Assert.IsTrue(revisions.All(revision => revision.Provenance == ReaderProvenance.Reconciliation));
        Assert.IsTrue(revisions.All(revision => revision.SeenAt == 1898831267));
        Assert.AreEqual(RetainedAnchor, archive.SearchReader(RetentionAccount, new("revised"), applicationUser: 2).Messages.Single().Anchor);
        Assert.IsEmpty(archive.SearchReader(OtherRetentionAccount, new("private"), applicationUser: 2).Messages);
        Assert.AreEqual(("receiving", true), archive.ReadTelegramCaptureHealth(RetentionAccount));
        var resume = archive.ReadLiveResume(RetentionAccount);
        Assert.AreEqual(7, resume.Receipt);
        CollectionAssert.AreEqual(new byte[] { 0x11, 0x22 }, resume.Position.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0x33 }, resume.ProtectedPeers.ToArray());
        Assert.AreEqual(3, archive.ReadLiveResume(OtherRetentionAccount).Receipt);
        var cursor = archive.ReadArchiveCursor(1);
        Assert.AreEqual(4, cursor.Sequence);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Expired), archive.ReadArchiveReplay(1, cursor with { Sequence = 1 }, 2));
        var replay = (ArchiveReplay.Available)archive.ReadArchiveReplay(1, cursor with { Sequence = 2 }, 2);
        Assert.AreEqual(3, replay.Events.Single().Cursor.Sequence);
        Assert.AreEqual(cursor, replay.Through);
        Assert.AreEqual(21, archive.ReadReaderSnapshot(1, 2).Chats.Single().Chat);
        var selectedReader = archive.ReadWorkspaceAccess(1, 2);
        Assert.IsNotNull(selectedReader);
        Assert.IsEmpty(selectedReader.Accounts);
        Assert.IsTrue(selectedReader.Chats.SetEquals([new(11, 21)]));
        AssertPlayableOriginal(archive, fixture);
    }

    private static void AssertPlayableOriginal(IArchiveMetadata archive, TemporaryArchive fixture)
    {
        var original = archive.ReadReaderOriginal(RetentionAccount, RetainedMedia, RetainedAnchor);
        Assert.IsNotNull(original);
        Assert.AreEqual(RetainedKey, original.Key);
        Assert.AreEqual(OriginalPreviewType.Wav, original.Preview);
        var chunk = archive.ReadReaderOriginalChunk(RetentionAccount, RetainedMedia, original, 0);
        var bytes = File.ReadAllBytes(RetainedPath(fixture));
        Assert.AreEqual(chunk.Length, bytes.Length);
        CollectionAssert.AreEqual(chunk.Sha256.ToArray(), SHA256.HashData(bytes));
        CollectionAssert.AreEqual(RetainedBytes, bytes);
        Assert.IsNull(archive.ReadReaderOriginal(OtherRetentionAccount, RetainedMedia, RetainedAnchor));
        Assert.IsNull(archive.ReadReaderOriginal(RetentionAccount, RetainedMedia, new(22, 17)));
    }

    private static string[] RetainedSqlFacts(TemporaryArchive fixture)
    {
        using var connection = OpenDatabase(fixture);
        return [
            (string)Scalar(connection, """
                SELECT group_concat(Id || ':' || Origin || ':' || ObservedAt || ':' || Disposition || ':' || Deleted || ':' || Body, '|')
                FROM (SELECT o.*, b.Origin, b.ObservedAt FROM MessageObservationRow o JOIN CaptureBatch b
                    ON (o.WorkspaceId, o.AccountId, o.BatchId) = (b.WorkspaceId, b.AccountId, b.Id) ORDER BY o.Id)
                """)!,
            (string)Scalar(connection, """
                SELECT group_concat(BatchId || ':' || Ordinal || ':' || Outcome || ':' || hex(ProtectedEvidence) || ':' ||
                    coalesce(RepeatedObservationId, 0), '|')
                FROM (SELECT * FROM CaptureInputRow WHERE BatchId <> 41 OR Ordinal <> 1 ORDER BY BatchId, Ordinal)
                """)!,
            (string)Scalar(connection, "SELECT group_concat(Body, '|') FROM (SELECT Body FROM SearchDocument ORDER BY Id)")!,
            (long)Scalar(connection, "SELECT count(*) FROM SearchDocumentIndex WHERE SearchDocumentIndex MATCH 'revised'")! == 1 ? "searchable" : "missing",
            (string)Scalar(connection, """
                SELECT group_concat(Receipt || ':' || hex(Position) || ':' || hex(ProtectedPeers) || ':' || Connection, '|')
                FROM (SELECT * FROM SourceCheckpoint ORDER BY AccountId)
                """)!,
            (string)Scalar(connection, "SELECT group_concat(UserId || ':' || PeerId) FROM TelegramChatGrant")!,
            (string)Scalar(connection, "SELECT CAST(Floor AS TEXT) || ':' || HighWater FROM BrowserStream WHERE WorkspaceId = 1")!,
            (string)Scalar(connection, "SELECT hex(Digest) || ':' || Received || ':' || Preview FROM MediaAcquisition WHERE MediaId = 61")!,
        ];
    }

    private RetentionCounts MeasureRetention(TemporaryArchive fixture, string phase)
    {
        using var connection = OpenDatabase(fixture);
        long Count(string sql) => (long)Scalar(connection, sql)!;
        long eligible = Count("""
                SELECT count(*) FROM CaptureInputRow i JOIN CaptureBatch b
                ON (b.WorkspaceId, b.AccountId, b.Id) = (i.WorkspaceId, i.AccountId, i.BatchId)
                WHERE i.Outcome = 5 AND i.ProtectedEvidence IS NULL AND b.Origin = 3 AND NOT EXISTS (
                    SELECT 1 FROM MessageObservationRow o
                    WHERE (o.WorkspaceId, o.AccountId, o.BatchId, o.Ordinal) = (i.WorkspaceId, i.AccountId, i.BatchId, i.Ordinal))
                """);
        var counts = new RetentionCounts(eligible, Count("SELECT count(*) FROM CaptureInputRow") - eligible,
            Count("SELECT count(*) FROM ArchiveJob WHERE Status = 7"),
            Count("SELECT count(*) FROM ArchiveJob WHERE Status = 2"),
            Count("SELECT count(*) FROM JobAttempt WHERE Result IS NULL"),
            Count("SELECT count(*) FROM JobAttempt WHERE Result = 2"),
            Count("SELECT count(*) FROM JobAttempt WHERE Result = 1"),
            Count("SELECT count(*) FROM CoverageInterval WHERE AccountId = 11"),
            Count("SELECT count(*) FROM CoverageInterval WHERE AccountId = 12"),
            Count("SELECT count(*) FROM CoverageInterval"));
        long walBytes = File.Exists(fixture.Database + "-wal") ? new FileInfo(fixture.Database + "-wal").Length : 0;
        TestContext.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{phase}: {counts}; reusable pages={Count("PRAGMA freelist_count")}; total pages={Count("PRAGMA page_count")}; page bytes={Count("PRAGMA page_size")}; database bytes={new FileInfo(fixture.Database).Length}; WAL bytes={walBytes}"));
        return counts;
    }

    private void ReportRetentionPlans(TemporaryArchive fixture)
    {
        using var connection = OpenDatabase(fixture);
        foreach (string sql in new[]
        {
            "SELECT Id FROM CoverageInterval WHERE WorkspaceId = 1 AND AccountId = 11 ORDER BY Id DESC LIMIT 1 OFFSET 2",
            "SELECT Id FROM CoverageInterval ORDER BY Id DESC LIMIT 1 OFFSET 4",
            """
            SELECT job.WorkspaceId, job.AccountId, job.Id FROM ArchiveJob job
            JOIN Peer peer ON (peer.WorkspaceId, peer.AccountId, peer.Id) = (job.WorkspaceId, job.AccountId, job.PeerId)
            WHERE job.Status = 7 AND job.AttemptId IS NULL
                AND NOT EXISTS (
                    SELECT 1 FROM JobAttempt attempt WHERE (attempt.WorkspaceId, attempt.AccountId, attempt.JobId) =
                        (job.WorkspaceId, job.AccountId, job.Id) AND attempt.Result IS NULL)
                AND (job.Kind = 2 OR job.Kind = 4 AND peer.InitialBackfillComplete
                    OR job.Kind = 3 AND EXISTS (
                        SELECT 1 FROM MediaAcquisition original WHERE (original.WorkspaceId, original.AccountId, original.JobId, original.MediaId) =
                            (job.WorkspaceId, job.AccountId, job.Id, job.MediaId) AND original.Phase = 5 AND NOT original.Damaged))
            ORDER BY job.Id, job.WorkspaceId LIMIT 1024
            """,
            "SELECT 1 FROM JobAttempt WHERE WorkspaceId = 1 AND AccountId = 12 AND JobId = 72 AND Result IS NULL",
        })
        {
            using var command = connection.CreateCommand();
            command.CommandText = "EXPLAIN QUERY PLAN " + sql;
            using var plan = command.ExecuteReader();
            while (plan.Read())
                TestContext.WriteLine(plan.GetString(3));
        }
    }

    private static void AssertRetentionIntegrity(TemporaryArchive fixture)
    {
        using var connection = OpenDatabase(fixture);
        Assert.AreEqual(0L, Scalar(connection, "SELECT count(*) FROM pragma_foreign_key_check"));
        Assert.AreEqual("ok", Scalar(connection, "PRAGMA integrity_check"));
    }

    private static string RetainedPath(TemporaryArchive fixture) => Path.Combine(fixture.Root, "media", "originals", RetainedKey.Value);

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed record RetentionCounts(long EligibleInputs, long ProtectedInputs, long FinishedJobs, long RunningJobs,
        long OpenAttempts, long ProgressAttempts, long CompletedAttempts, long FirstCoverage, long SecondCoverage, long OverallCoverage);
}
