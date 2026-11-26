using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Data.Common;
using TeleVault.Data;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class SqliteArchiveMetadataTests
{
    [TestMethod]
    public void FreshArchiveIsCompatibleWithTheDeclaredRuntime()
    {
        using var temporary = new TemporaryArchive();
        using var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: true);

        var runtime = archive.ReadRuntime();
        Assert.AreEqual("wal", runtime.JournalMode);
        Assert.AreEqual(2L, runtime.Synchronous);
        Assert.IsTrue(runtime.ForeignKeys);
        Assert.IsTrue(runtime.Fts5);
        Assert.IsTrue(Version.TryParse(runtime.Version, out _));
        Assert.AreEqual(temporary.Identity.Value, File.ReadAllText(Path.Combine(temporary.Root, "store.id")));
    }

    [TestMethod]
    public void OpensExistingArchiveWithoutResettingCheckpoint()
    {
        using var temporary = new TemporaryArchive();
        using (SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: true)) { }
        using (var connection = OpenDatabase(temporary))
        {
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName) VALUES (1, 11, 'Synthetic account', 'synthetic account');
                INSERT INTO SourceCheckpoint (WorkspaceId, AccountId, Receipt, Position, ProtectedPeers, Connection, Generation)
                VALUES (1, 11, 27, X'1122', X'', 2, 1);
                """;
            seed.ExecuteNonQuery();
        }

        using var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false);
        using var inspect = OpenDatabase(temporary);
        using var command = inspect.CreateCommand();
        command.CommandText = "SELECT hex(Position) FROM SourceCheckpoint WHERE WorkspaceId = 1 AND AccountId = 11";
        Assert.AreEqual("1122", command.ExecuteScalar());
    }

    [TestMethod]
    public void VersionOneArchiveUpgradesItsExistingAdministratorAndRetainsTheArchive()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);
        using (var connection = OpenDatabase(temporary))
        using (var db = SqliteArchiveDatabase.Context(connection))
        {
            db.GetService<IMigrator>().Migrate("20261122190209_InitialArchive");
            db.Add(new ArchiveStore { Identity = temporary.Identity, LastId = 51 });
            db.SaveChanges();
        }
        using var migrated = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false);
        Assert.IsNull(migrated.ReadAdministrator());
        var credentials = new AdministratorCredentials("synthetic verifier", "synthetic digest");
        Assert.IsTrue(migrated.TrySetAdministrator(null, credentials));
        using var inspect = OpenDatabase(temporary);
        using var command = inspect.CreateCommand();
        command.CommandText = "SELECT LastId FROM ArchiveStore";
        Assert.AreEqual(51L, command.ExecuteScalar());
        command.CommandText = "PRAGMA user_version";
        Assert.AreEqual((long)SqliteArchiveDatabase.SchemaVersion, command.ExecuteScalar());
    }

    [TestMethod]
    public void StatisticsRefreshMigrationPreservesExistingPersonalSettings()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);
        using (var connection = OpenDatabase(temporary))
        using (var db = SqliteArchiveDatabase.Context(connection))
        {
            db.GetService<IMigrator>().Migrate("20261124233503_StatisticsMenuPreference");
            db.Add(new ArchiveStore { Identity = temporary.Identity });
            db.SaveChanges();
            db.Database.ExecuteSqlRaw("""
                INSERT INTO ReaderPersonalSettings (WorkspaceId, UserId, Wallpaper, Notifications, StatisticsMenuHidden)
                VALUES (1, 1, 0, 1, 1)
                """);
        }

        using (var upgraded = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false))
        {
            Assert.AreEqual(new ReaderStatisticsPreference(true, 0), upgraded.ReadStatisticsPreference(1, 1));
            Assert.IsTrue(upgraded.ReadNotifications(1, 1));
            upgraded.WriteStatisticsPreference(1, 1, new(RefreshMinutes: 15));
        }

        using var reopened = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false);
        Assert.AreEqual(new ReaderStatisticsPreference(true, 15), reopened.ReadStatisticsPreference(1, 1));
    }

    [TestMethod]
    public void VersionSeventeenWorkKeepsItsProgressAndLeavesUnrecordedSuccessUnknown()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);
        using (var connection = OpenDatabase(temporary))
        using (var db = SqliteArchiveDatabase.Context(connection))
        {
            db.GetService<IMigrator>().Migrate("20261125033059_StatisticsRefreshPreference");
            db.Add(new ArchiveStore { Identity = temporary.Identity, LastId = 31 });
            db.SaveChanges();
            db.Database.ExecuteSqlRaw("""
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName)
                VALUES (1, 11, 'Synthetic account', 'synthetic account');
                INSERT INTO AccountControl (WorkspaceId, AccountId, Generation, Revision, PolicyRevision, SourceEnabled, Paused)
                VALUES (1, 11, 1, 0, 0, 1, 0);
                INSERT INTO TelegramAccountGrant (WorkspaceId, AccountId, UserId) VALUES (1, 11, 1);
                INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
                VALUES (1, 11, 21, 21, 2, 99, 'Synthetic chat', 'synthetic chat', 1);
                INSERT INTO ArchiveJob (WorkspaceId, AccountId, Id, Kind, Target, PeerId, Status, Progress, Failures, EligibleAt, Episode)
                VALUES (1, 11, 31, 4, '21', 21, 3, 5, 1, 1898831267, 2);
                """);
        }

        using (SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false)) { }
        using var reopened = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false);
        var job = reopened.ReadArchiveJobs(1, 11, 0).Single();
        Assert.AreEqual(31, job.Id);
        Assert.AreEqual(5, job.Progress);
        Assert.AreEqual(1, job.Failures);
        Assert.AreEqual(ArchiveJobStatus.RetryScheduled, job.Status);
        Assert.IsNull(job.LastSuccessAt);
    }

    [TestMethod]
    public void VersionEighteenRepliesKeepTheirOriginalLocalTargetsAfterUpgrade()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);
        using (var connection = OpenDatabase(temporary))
        using (var db = SqliteArchiveDatabase.Context(connection))
        {
            db.GetService<IMigrator>().Migrate("20261125042432_ArchiveJobLastSuccess");
            db.Add(new ArchiveStore { Identity = temporary.Identity, LastId = 51 });
            db.SaveChanges();
            db.Database.ExecuteSqlRaw("""
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName) VALUES (1, 11, 'Synthetic account', 'synthetic account');
                INSERT INTO CapturePolicy (WorkspaceId, AccountId, Desired, Applied) VALUES (1, 11, 0, 0);
                INSERT INTO TelegramAccountGrant (WorkspaceId, AccountId, UserId) VALUES (1, 11, 1);
                INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
                VALUES (1, 11, 21, 21, 2, 99, 'Synthetic chat', 'synthetic chat', 1);
                INSERT INTO Message (WorkspaceId, AccountId, Id, PeerId, SourceId) VALUES (1, 11, 31, 21, 17), (1, 11, 32, 21, 18);
                INSERT INTO CaptureBatch (WorkspaceId, AccountId, Id, Delivery, Generation, PolicyRevision, ControlRevision, Origin, ObservedAt)
                VALUES (1, 11, 41, '01112233-4455-6677-8899-AABBCCDDEEFF', 1, 0, 0, 1, 1898831267);
                INSERT INTO CaptureInputRow (WorkspaceId, AccountId, BatchId, Ordinal, Outcome)
                VALUES (1, 11, 41, 0, 1), (1, 11, 41, 1, 1);
                INSERT INTO MessageObservationRow (WorkspaceId, AccountId, Id, MessageId, BatchId, Ordinal, Disposition, SourceIdentity,
                    Deleted, Body, ReplyTo, SenderDisplay)
                VALUES (1, 11, 50, 31, 41, 0, 1, X'01', 0, 'Retained original', NULL, 'Synthetic sender'),
                    (1, 11, 51, 32, 41, 1, 1, X'02', 0, 'Retained reply', 17, NULL);
                """);
        }

        var scope = new AccountArchive(1, 11);
        Guid handle;
        using (var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false))
        {
            archive.RebuildProjections(scope);
            var reply = archive.ReadReaderTimeline(scope, 21, new(ReaderTimelinePage.Latest)).Rows.Single(row => row.Anchor.Message == 18);
            Assert.AreEqual(new ReaderReply(new(21, 17), "Synthetic sender", "Retained original", false), reply.Reply);
            handle = archive.GetOrCreateReaderMessageLink(scope, new(21, 17));
        }
        using var reopened = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false);
        Assert.AreEqual(new ReaderArchivedLinkTarget(11, 21, 17, null), reopened.ResolveReaderMessageLink(1, 1, handle));
        Assert.AreEqual(handle, reopened.GetOrCreateReaderMessageLink(scope, new(21, 17)));
        using var inspect = OpenDatabase(temporary);
        using var command = inspect.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.AreEqual((long)SqliteArchiveDatabase.SchemaVersion, command.ExecuteScalar());
    }

    [TestMethod]
    public void VersionTwentyFiveRetainsArchiveProvenanceAndMovesWorkAcknowledgements()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);
        using (var connection = OpenDatabase(temporary))
        using (var db = SqliteArchiveDatabase.Context(connection))
        {
            db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = 1");
            db.GetService<IMigrator>().Migrate("20261125154608_ConfirmedArchiveErasure");
            db.Add(new ArchiveStore { Identity = temporary.Identity, LastId = 100 });
            db.SaveChanges();
            db.Database.ExecuteSqlRaw("""
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName)
                VALUES (1, 11, 'Synthetic account', 'synthetic account');
                INSERT INTO AccountControl (WorkspaceId, AccountId, Generation, Revision, PolicyRevision, SourceEnabled, Paused)
                VALUES (1, 11, 1, 0, 0, 1, 0);
                INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
                VALUES (1, 11, 21, 21, 2, 99, 'Synthetic chat', 'synthetic chat', 1);
                INSERT INTO CaptureBatch (WorkspaceId, AccountId, Id, Delivery, Generation, PolicyRevision, ControlRevision, Origin, ObservedAt)
                VALUES (1, 11, 41, '01112233-4455-6677-8899-AABBCCDDEEFF', 1, 0, 0, 3, 1898831267),
                       (1, 11, 42, '11112233-4455-6677-8899-AABBCCDDEEFF', 1, 0, 0, 1, 1898831268);
                INSERT INTO CaptureInputRow (WorkspaceId, AccountId, BatchId, Ordinal, Outcome, ProtectedEvidence)
                VALUES (1, 11, 41, 0, 5, NULL), (1, 11, 41, 1, 5, NULL), (1, 11, 41, 2, 5, X'01'),
                       (1, 11, 42, 0, 5, NULL);
                INSERT INTO CoverageInterval (WorkspaceId, AccountId, Id, BatchId, At, Reason)
                VALUES (1, 11, 43, 42, 1898831268, 3);
                INSERT INTO Message (WorkspaceId, AccountId, Id, PeerId, SourceId) VALUES (1, 11, 31, 21, 17);
                INSERT INTO MessageObservationRow (WorkspaceId, AccountId, Id, MessageId, BatchId, Ordinal, Disposition,
                    SourceIdentity, Deleted, Body)
                VALUES (1, 11, 51, 31, 41, 0, 1, X'01', 0, 'Retained original');
                INSERT INTO MediaRevision (WorkspaceId, AccountId, Id, ObservationId, Position, Kind, FileName)
                VALUES (1, 11, 61, 51, 0, 2, 'synthetic.bin');
                INSERT INTO ArchiveJob (WorkspaceId, AccountId, Id, Kind, Target, PeerId, MediaId, Status, Progress,
                    Failures, EligibleAt, Episode, LastSuccessAt)
                VALUES (1, 11, 62, 3, 'media:61', 21, 61, 7, 8, 0, 0, 2, 1898831269),
                       (1, 11, 63, 4, 'chat:21', 21, NULL, 7, 4, 0, 0, 1, 1898831269);
                INSERT INTO JobAttempt (WorkspaceId, AccountId, JobId, Id, Owner, Generation, PolicyRevision,
                    ControlRevision, Episode, ExpiresAt, Result)
                VALUES (1, 11, 62, 65, '11112233-4455-6677-8899-AABBCCDDEEFF', 1, 0, 0, 1, 1898831269, 2),
                       (1, 11, 62, 66, '11112233-4455-6677-8899-AABBCCDDEEFF', 1, 0, 0, 2, 1898831269, 1);
                INSERT INTO Blob (WorkspaceId, AccountId, Id, StorageKey)
                VALUES (1, 11, 70, '0123456789abcdef0123456789abcdef');
                INSERT INTO MediaAcquisition (WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase,
                    Received, Checked, Digest, Reserved, Damaged)
                VALUES (1, 11, 61, 62, 70, 5, 8, 8, zeroblob(32), 0, 0);
                """);
        }

        using (var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false))
            archive.MaintainArchiveRetention(100, 1000);

        using var inspect = OpenDatabase(temporary);
        Assert.AreEqual(3L, Scalar("SELECT count(*) FROM CaptureInputRow"));
        Assert.AreEqual(0L, Scalar("SELECT count(*) FROM CaptureInputRow WHERE BatchId = 41 AND Ordinal = 1"));
        Assert.AreEqual(1L, Scalar("SELECT count(*) FROM MessageObservationRow"));
        Assert.AreEqual(0L, Scalar("SELECT count(*) FROM ArchiveJob"));
        Assert.AreEqual(0L, Scalar("SELECT count(*) FROM JobAttempt"));
        Assert.AreEqual(66L, Scalar("SELECT PublishedAttemptId FROM MediaAcquisition"));
        Assert.AreEqual(1898831269L, Scalar("SELECT AvailableAt FROM MediaAcquisition"));
        Assert.AreEqual(1L, Scalar("SELECT HasKnownCaptureGap FROM AccountControl"));
        Assert.AreEqual(1L, Scalar("SELECT InitialBackfillComplete FROM Peer"));
        Assert.AreEqual(0L, Scalar("SELECT count(*) FROM pragma_foreign_key_check"));

        object? Scalar(string sql)
        {
            using var command = inspect.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }
    }

    [TestMethod]
    public void RefusesFutureSchemaWithoutChangingDatabase()
    {
        using var temporary = new TemporaryArchive();
        using (SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: true)) { }
        using (var connection = OpenDatabase(temporary))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 999";
            command.ExecuteNonQuery();
        }

        byte[] before = File.ReadAllBytes(temporary.Database);
        Assert.ThrowsExactly<InvalidDataException>(
            () => SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(temporary.Database));
    }

    [TestMethod]
    public void PreviouslyConfiguredArchiveDoesNotRecreateMissingDatabase()
    {
        using var temporary = new TemporaryArchive();
        Assert.ThrowsExactly<InvalidDataException>(
            () => SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false));
        Assert.IsFalse(File.Exists(temporary.Database));
        Assert.IsFalse(File.Exists(Path.Combine(temporary.Root, "writer.lock")));
    }

    [TestMethod]
    public void InitialSetupCanRetryAfterWritingTheStoreMarker()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);

        Assert.ThrowsExactly<InvalidDataException>(
            () => SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: false));
        using var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: true);
        Assert.IsTrue(archive.ReadRuntime().Fts5);
    }

    [TestMethod]
    public void FailedInitialMigrationRollsBackSchemaAndCanRetry()
    {
        using var temporary = new TemporaryArchive();
        using (var connection = OpenDatabase(temporary))
        {
            using var db = new ArchiveDbContext(new DbContextOptionsBuilder<ArchiveDbContext>()
                .UseSqlite(connection, sqlite => sqlite.MigrationsAssembly(typeof(SqliteArchiveDatabase).Assembly.FullName))
                .AddInterceptors(new InterruptMigration()).Options);
            Assert.ThrowsExactly<InvalidOperationException>(() => db.Database.Migrate());
            using var inspect = connection.CreateCommand();
            inspect.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE tbl_name NOT IN ('__EFMigrationsHistory','__EFMigrationsLock')";
            Assert.AreEqual(0L, inspect.ExecuteScalar());
        }

        using var archive = SqliteArchiveDatabase.Open(temporary.Root, temporary.Identity, create: true);
        Assert.IsTrue(archive.ReadRuntime().Fts5);
        Assert.AreEqual(1L, archive.CreateTelegramAccount(1, "Synthetic recovered account").Scope.AccountId);
    }

    private sealed class InterruptMigration : DbCommandInterceptor
    {
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result)
        {
            if (command.CommandText.Contains("CREATE VIRTUAL TABLE PeerNameIndex", StringComparison.Ordinal))
                throw new InvalidOperationException("Synthetic migration interruption.");
            return result;
        }
    }

    private static SqliteConnection OpenDatabase(TemporaryArchive temporary)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = temporary.Database,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private sealed class TemporaryArchive : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("TeleVault-storage-").FullName;
        public string Database => Path.Combine(Root, "archive.sqlite3");
        public ArchiveIdentity Identity { get; } = new("0123456789abcdef0123456789abcdef");

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
