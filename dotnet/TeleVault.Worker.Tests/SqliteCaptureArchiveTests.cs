using System.Collections.Immutable;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class SqliteCaptureArchiveTests
{
    private static readonly TelegramPeer Selected = new(TelegramPeerKind.Channel, 200);
    private static readonly TelegramPeer Unselected = new(TelegramPeerKind.Channel, 201);

    [TestMethod]
    public void CommitsEveryOutcomeAndRetainsRepeatedEditsAcrossRestart()
    {
        using var fixture = new ArchiveFixture();
        var first = fixture.Batch(0, 31, Message(1, "alpha", downloadable: true), Message(2, "beta"),
            Message(3, "alpha"), Message(3, "alpha"), Message(1, "excluded", peer: Unselected));
        using (var writer = fixture.Open())
            Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(first));

        using var reopened = fixture.Open();
        Assert.AreEqual(CaptureCommit.AlreadyCommitted, reopened.CommitLive(first));
        Assert.AreEqual(CaptureCommit.ConflictingDelivery, reopened.CommitLive(first with { PreviousReceipt = 1 }));
        Assert.AreEqual(1, reopened.ReadLiveResume(fixture.Authority.Scope).Receipt);
        Assert.AreEqual(0, reopened.ReadLiveResume(new AccountArchive(1, 12)).Receipt);
        Assert.AreEqual((byte)31, reopened.ReadLiveResume(fixture.Authority.Scope).Position.Single());

        Assert.AreEqual("alpha,beta,alpha", fixture.Value("SELECT group_concat(body, ',') FROM (SELECT body FROM captured_observation ORDER BY id)"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM capture_replay"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM capture_input WHERE outcome = 2 AND peer_id IS NULL"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM archive_jobs WHERE kind = 3"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM work_chat"));
        Assert.AreEqual(1L, fixture.Value("SELECT high_water FROM browser_streams WHERE workspace_id = 1"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM reader_message_fts WHERE reader_message_fts MATCH 'alpha'"));
        Assert.AreEqual(0L, fixture.Value("SELECT count(*) FROM reader_message_fts WHERE reader_message_fts MATCH 'beta'"));
    }

    [TestMethod]
    public void FailureAtPublicationRollsBackTheEntireIntakeAndCanRetry()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        fixture.Execute("""
            CREATE TRIGGER synthetic_failure BEFORE INSERT ON browser_notifications
            BEGIN SELECT RAISE(ABORT, 'synthetic transaction failure'); END;
            """);
        var batch = fixture.Batch(0, 10, Message(1, "synthetic", downloadable: true));
        Assert.ThrowsExactly<SqliteException>(() => writer.CommitLive(batch));
        Assert.AreEqual(0, writer.ReadLiveResume(fixture.Authority.Scope).Receipt);
        foreach (string table in new[] { "capture_batch", "capture_input", "captured_observation",
            "captured_media", "archive_jobs", "current_message", "reader_documents" })
            Assert.AreEqual(0L, fixture.Value($"SELECT count(*) FROM {table}"), table);

        fixture.Execute("DROP TRIGGER synthetic_failure");
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(batch));
        Assert.AreEqual((byte)10, writer.ReadLiveResume(fixture.Authority.Scope).Position.Single());
    }

    [TestMethod]
    public void RejectsStaleAuthoritiesAndRecordsAGapWithoutReplacingTheRecoveryVector()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        var start = fixture.Batch(0, 10, Message(1, "alive"));
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(start));
        fixture.Execute("UPDATE work_account SET generation = 5, control_revision = 7");

        var next = fixture.Batch(1, 99, new UnresolvedCapture(null, 20, [42]));
        Assert.AreEqual(CaptureCommit.Fenced, writer.CommitLive(next));
        var fresh = fixture.Authority with { Generation = 5, ControlRevision = 7 };
        Assert.AreEqual(CaptureCommit.Fenced, writer.CommitLive(next with { Authority = fresh, PreviousReceipt = 99 }));
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(next with
        {
            Authority = fresh,
            Coverage = CaptureCoverage.Interrupted,
            Checkpoint = null,
        }));

        var recovered = writer.ReadLiveResume(fixture.Authority.Scope);
        Assert.AreEqual(2, recovered.Receipt);
        Assert.AreEqual((byte)10, recovered.Position.Single());
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM capture_coverage WHERE reason = 2"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM archive_jobs WHERE kind = 2"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM captured_observation"));
    }

    [TestMethod]
    public void RetainsConflictingEvidenceWithoutResurrectingADeletion()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        var delete = new MessageObservation(Selected, 20, new SourceTransition(Selected.Id, 3), [15], new DeletedMessage());
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(fixture.Batch(0, 10,
            Message(1, "before"), delete, Message(2, "older"), Message(4, "uncertain"))));

        Assert.AreEqual("1,1,2,4", fixture.Value("SELECT group_concat(disposition, ',') FROM (SELECT disposition FROM captured_observation ORDER BY id)"));
        Assert.AreEqual(1L, fixture.Value("SELECT deleted FROM reader_current"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM capture_coverage WHERE reason = 3"));
    }

    private static MessageObservation Message(int pts, string body, bool downloadable = false, TelegramPeer? peer = null)
    {
        peer ??= Selected;
        ImmutableArray<CapturedMedia> media = downloadable
            ? [new(CapturedMediaKind.Document, 3, "application/octet-stream", "synthetic.bin", 8, [1])]
            : [];
        return new MessageObservation(peer, 20, new SourceTransition(peer.Id, pts),
            ImmutableArray.Create(Encoding.UTF8.GetBytes(body)), new PresentMessage(body, media));
    }

    private sealed class ArchiveFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-capture-");
        private readonly ArchiveIdentity _identity = new("0123456789abcdef0123456789abcdef");
        private readonly SqliteConnection _inspect;

        internal ArchiveFixture()
        {
            using (SqliteArchiveMetadata.Open(_root.FullName, _identity, create: true)) { }

            _inspect = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root.FullName, "archive.sqlite3"),
                Pooling = false,
            }.ToString());
            _inspect.Open();
            Execute("""
                INSERT INTO accounts VALUES (1, 11, 'synthetic account'), (1, 12, 'other synthetic account');
                INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused, control_revision)
                VALUES (1, 11, 4, 3, 1, 0, 6);
                INSERT INTO chats (workspace_id, account_id, id, name, selected)
                VALUES (1, 11, 30, 'selected', 1), (1, 11, 31, 'unselected', 0);
                INSERT INTO chat_source VALUES (1, 11, 30, 3, 200), (1, 11, 31, 3, 201);
                INSERT INTO live_capture_interest VALUES (1, 11, 30, 3);
                """);
        }

        internal LiveCaptureAuthority Authority { get; } = new(new AccountArchive(1, 11), 4, 3, 6);

        internal SqliteArchiveMetadata Open() => SqliteArchiveMetadata.Open(_root.FullName, _identity, create: false);

        internal LiveCaptureBatch Batch(long receipt, byte position, params ImmutableArray<CaptureInput> inputs) =>
            new(Authority, receipt, Guid.NewGuid(), new EligibleCheckpoint([position], [9]), inputs);

        internal object? Value(string sql)
        {
            using var command = _inspect.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }

        internal void Execute(string sql)
        {
            using var command = _inspect.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            _inspect.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
