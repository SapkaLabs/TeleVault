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
                INSERT INTO workspaces (id) VALUES (2);
                INSERT INTO browser_streams (workspace_id, epoch) VALUES (2, lower(hex(randomblob(16))));
                INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource) VALUES (2, unixepoch(), 1, 2);
                UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = 2;
                """);
        }

        using var reopened = fixture.Open();
        var cursor = reopened.ReadArchiveCursor(1);
        Assert.AreEqual(initial.Epoch, cursor.Epoch);
        var after = (ArchiveReplay.Available)reopened.ReadArchiveReplay(1, initial);
        var item = after.Events.Single();
        Assert.AreEqual(cursor, item.Cursor);
        Assert.AreEqual(1L, item.Account);
        Assert.AreEqual(ArchiveResource.Account, item.Resource);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Foreign), reopened.ReadArchiveReplay(1, initial with { Workspace = 2 }));
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Future), reopened.ReadArchiveReplay(1, cursor with { Sequence = cursor.Sequence + 1 }));
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Expired), reopened.ReadArchiveReplay(1, initial with { Epoch = new string('0', 32) }));
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Malformed), reopened.ReadArchiveReplay(1, initial with { Epoch = "invalid" }));
    }

    [TestMethod]
    public void CountAndAgePruningAdvanceTheRetainedFloorWithoutDeletingAccountState()
    {
        using var fixture = new Fixture();
        using var archive = fixture.Open(create: true);
        var initial = archive.ReadArchiveCursor(1);
        fixture.Execute("""
            WITH RECURSIVE series(n) AS (VALUES (1) UNION ALL SELECT n + 1 FROM series WHERE n < 10000)
            INSERT INTO browser_notifications (workspace_id, committed_at, resource)
            SELECT 1, unixepoch(), 1 FROM series;
            UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = 1;
            """);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.SlowReader), archive.ReadArchiveReplay(1, initial));
        archive.CreateTelegramAccount(1, "Synthetic retained account");
        Assert.AreEqual(10_000L, fixture.Scalar("SELECT count(*) FROM browser_notifications WHERE workspace_id = 1"));
        var latest = archive.ReadArchiveCursor(1);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Expired), archive.ReadArchiveReplay(1, initial));

        fixture.Execute("UPDATE browser_notifications SET committed_at = unixepoch() - 86400 WHERE workspace_id = 1");
        var afterAge = (ArchiveReplay.Available)archive.ReadArchiveReplay(1, latest);
        Assert.IsTrue(afterAge.Events.IsEmpty);
        Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM browser_notifications WHERE workspace_id = 1"));
        Assert.AreEqual(latest.Sequence, fixture.Scalar("SELECT floor FROM browser_streams WHERE workspace_id = 1"));
        Assert.HasCount(1, archive.ReadTelegramSetup(1).Accounts);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-replay-");
        private static readonly ArchiveIdentity Identity = new("0123456789abcdef0123456789abcdef");

        internal SqliteArchiveMetadata Open(bool create = false) => SqliteArchiveMetadata.Open(_root.FullName, Identity, create);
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
