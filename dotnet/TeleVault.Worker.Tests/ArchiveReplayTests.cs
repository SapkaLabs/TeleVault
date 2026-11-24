using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class ArchiveReplayTests
{
    [TestMethod]
    public void HealthyReopenRetainsEpochAndOnlyReturnsRequestedWorkspaceEvents()
    {
        using var fixture = new Fixture();
        ArchiveCursor initial;
        using (var archive = fixture.Open(create: true))
        {
            initial = archive.ReadArchiveCursor(1);
            archive.CreateTelegramAccount(1, "Synthetic local account");
            fixture.Execute("""
                INSERT INTO Workspace (Id) VALUES (2);
                INSERT INTO BrowserStream (WorkspaceId, Epoch, HighWater, Floor)
                VALUES (2, '01112233-4455-6677-8899-AABBCCDDEEFF', 0, 0);
                INSERT INTO BrowserNotification (WorkspaceId, Id, CommittedAt, Resource) VALUES (2, 1, unixepoch(), 2);
                UPDATE BrowserStream SET HighWater = 1 WHERE WorkspaceId = 2;
                """);
        }

        using var reopened = fixture.Open();
        var cursor = reopened.ReadArchiveCursor(1);
        Assert.AreEqual(initial.Epoch, cursor.Epoch);
        var after = (ArchiveReplay.Available)reopened.ReadArchiveReplay(1, initial, 1);
        var item = after.Events.Single();
        Assert.AreEqual(cursor, item.Cursor);
        Assert.AreEqual(1L, item.Account);
        Assert.AreEqual(ArchiveResource.Account, item.Resource);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Foreign), reopened.ReadArchiveReplay(1, initial with { Workspace = 2 }, 1));
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Future), reopened.ReadArchiveReplay(1, cursor with { Sequence = cursor.Sequence + 1 }, 1));
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Expired), reopened.ReadArchiveReplay(1, initial with { Epoch = new string('0', 32) }, 1));
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Malformed), reopened.ReadArchiveReplay(1, initial with { Epoch = "invalid" }, 1));
    }

    [TestMethod]
    public void CountAndAgePruningAdvanceTheRetainedFloorWithoutDeletingAccountState()
    {
        using var fixture = new Fixture();
        using var archive = fixture.Open(create: true);
        var initial = archive.ReadArchiveCursor(1);
        fixture.Execute("""
            WITH RECURSIVE series(n) AS (VALUES (1) UNION ALL SELECT n + 1 FROM series WHERE n < 10000)
            INSERT INTO BrowserNotification (WorkspaceId, Id, CommittedAt, Resource)
            SELECT 1, n, unixepoch(), 1 FROM series;
            UPDATE BrowserStream SET HighWater = 10000 WHERE WorkspaceId = 1;
            """);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.SlowReader), archive.ReadArchiveReplay(1, initial, 1));
        archive.CreateTelegramAccount(1, "Synthetic retained account");
        Assert.AreEqual(10_000L, fixture.Scalar("SELECT count(*) FROM BrowserNotification WHERE WorkspaceId = 1"));
        var latest = archive.ReadArchiveCursor(1);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Expired), archive.ReadArchiveReplay(1, initial, 1));

        fixture.Execute("UPDATE BrowserNotification SET CommittedAt = unixepoch() - 86400 WHERE WorkspaceId = 1");
        var afterAge = (ArchiveReplay.Available)archive.ReadArchiveReplay(1, latest, 1);
        Assert.IsTrue(afterAge.Events.IsEmpty);
        Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM BrowserNotification WHERE WorkspaceId = 1"));
        Assert.AreEqual(latest.Sequence, fixture.Scalar("SELECT floor FROM BrowserStream WHERE WorkspaceId = 1"));
        Assert.HasCount(1, archive.ReadTelegramSetup(1).Accounts);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-replay-");
        private static readonly ArchiveIdentity Identity = new("0123456789abcdef0123456789abcdef");

        internal IArchiveMetadata Open(bool create = false) => SqliteArchiveDatabase.Open(_root.FullName, Identity, create);
        internal long Scalar(string sql) => (long)Command(sql, command => command.ExecuteScalar())!;
        internal void Execute(string sql) => Command(sql, command => command.ExecuteNonQuery());

        private object? Command(string sql, Func<SqliteCommand, object?> execute)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root.FullName, "archive.sqlite3"), Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return execute(command);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
