using System.Collections.Immutable;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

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

        Assert.AreEqual("alpha,beta,alpha", fixture.Value("SELECT group_concat(body, ',') FROM (SELECT body FROM MessageObservationRow ORDER BY id)"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM CaptureInputRow WHERE RepeatedObservationId IS NOT NULL"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM CaptureInputRow WHERE outcome = 2 AND SourcePeerId IS NULL"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM ArchiveJob WHERE kind = 3"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM ArchiveJob WHERE PeerId = 30"));
        Assert.AreEqual(1L, fixture.Value("SELECT HighWater FROM BrowserStream WHERE WorkspaceId = 1"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM SearchDocumentIndex WHERE SearchDocumentIndex MATCH 'alpha'"));
        Assert.AreEqual(0L, fixture.Value("SELECT count(*) FROM SearchDocumentIndex WHERE SearchDocumentIndex MATCH 'beta'"));
    }

    [TestMethod]
    public void FailureAtPublicationRollsBackTheEntireIntakeAndCanRetry()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        fixture.Execute("""
            CREATE TRIGGER synthetic_failure BEFORE INSERT ON BrowserNotification
            BEGIN SELECT RAISE(ABORT, 'synthetic transaction failure'); END;
            """);
        var batch = fixture.Batch(0, 10, Message(1, "synthetic", downloadable: true));
        Assert.ThrowsExactly<SqliteException>(() => writer.CommitLive(batch));
        Assert.AreEqual(0, writer.ReadLiveResume(fixture.Authority.Scope).Receipt);
        foreach (string table in new[] { "CaptureBatch", "CaptureInputRow", "MessageObservationRow",
            "MediaRevision", "ArchiveJob", "CurrentConversation", "SearchDocument" })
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
        fixture.Execute("UPDATE AccountControl SET generation = 5, Revision = 7");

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
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM CoverageInterval WHERE reason = 2"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM ArchiveJob WHERE kind = 2"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM MessageObservationRow"));
    }

    [TestMethod]
    public void RetainsConflictingEvidenceWithoutResurrectingADeletion()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        var delete = new MessageObservation(Selected, 20, new SourceTransition(Selected.Id, 3), [15], new DeletedMessage());
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(fixture.Batch(0, 10,
            Message(1, "before"), delete, Message(2, "older"), Message(4, "uncertain"))));

        Assert.AreEqual("1,1,2,4", fixture.Value("SELECT group_concat(disposition, ',') FROM (SELECT disposition FROM MessageObservationRow ORDER BY id)"));
        Assert.AreEqual(1L, fixture.Value("SELECT observation.Deleted FROM CurrentConversation current JOIN MessageObservationRow observation ON observation.Id = current.ObservationId"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM CoverageInterval WHERE reason = 3"));
    }

    [TestMethod]
    public void ReconciliationSkipsRepeatReceiptsButRetainsReactionChanges()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        var original = Message(1, "retained");
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(fixture.Batch(0, 10, original)));

        writer.ScheduleTelegramReconciliation(fixture.Authority);
        var claim = writer.TryClaimTelegramHistory(fixture.Authority);
        Assert.IsNotNull(claim);
        Assert.IsFalse(claim.Backfill);
        var reactions = new ArchiveReactionSet([new(ArchivedReactionKind.Paid, "star", 2)]);
        var repeated = original with
        {
            Transition = null,
            State = ((PresentMessage)original.State) with { Reactions = reactions },
        };
        Assert.IsTrue(writer.TryCommitTelegramHistory(claim, new TelegramHistoryPage(claim.Request, 20, 20, [repeated])));

        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM CaptureInputRow"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM MessageObservationRow"));
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM ArchivedReactionSnapshot"));
        Assert.AreEqual(0L, fixture.Value("SELECT count(*) FROM JobAttempt WHERE Result = 2"));
        Assert.AreEqual(1, writer.ReadLiveResume(fixture.Authority.Scope).Receipt);
    }

    [TestMethod]
    public void RoutineReconciliationStopsAfterThreePagesAndAnInterruptionCanScanDeeper()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        writer.ScheduleTelegramReconciliation(fixture.Authority);
        CommitPages(3);
        Assert.IsNull(writer.TryClaimTelegramHistory(fixture.Authority));

        writer.MarkTelegramCaptureInterrupted(fixture.Authority);
        CommitPages(4);
        Assert.IsNotNull(writer.TryClaimTelegramHistory(fixture.Authority));

        void CommitPages(int count)
        {
            for (int page = 0; page < count; page++)
            {
                var claim = writer.TryClaimTelegramHistory(fixture.Authority);
                Assert.IsNotNull(claim);
                Assert.IsFalse(claim.Backfill);
                int message = 20 - page;
                var observation = Message(1, "synthetic") with { MessageId = message, Transition = null };
                Assert.IsTrue(writer.TryCommitTelegramHistory(claim, new TelegramHistoryPage(claim.Request, message, 20, [observation])));
            }
        }
    }

    [TestMethod]
    public void PruningCoverageHistoryLeavesTheKnownGapVisible()
    {
        using var fixture = new ArchiveFixture();
        using var writer = fixture.Open();
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(fixture.Batch(0, 10) with
        {
            Coverage = CaptureCoverage.Interrupted,
        }));
        Assert.AreEqual(CaptureCommit.Committed, writer.CommitLive(fixture.Batch(1, 11) with
        {
            Coverage = CaptureCoverage.Unverified,
        }));

        writer.MaintainArchiveRetention(coveragePerAccount: 1, coverageOverall: 1);
        Assert.AreEqual(1L, fixture.Value("SELECT count(*) FROM CoverageInterval WHERE Reason = 1"));
        Assert.AreEqual(0L, fixture.Value("SELECT count(*) FROM CoverageInterval WHERE Reason = 2"));
        Assert.AreEqual(("receiving", true), writer.ReadTelegramCaptureHealth(fixture.Authority.Scope));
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
            using (SqliteArchiveDatabase.Open(_root.FullName, _identity, create: true)) { }

            _inspect = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root.FullName, "archive.sqlite3"),
                Pooling = false,
            }.ToString());
            _inspect.Open();
            Execute("""
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName) VALUES
                    (1, 11, 'Synthetic account', 'synthetic account'), (1, 12, 'Other synthetic account', 'other synthetic account');
                INSERT INTO AccountControl (WorkspaceId, AccountId, Generation, PolicyRevision, SourceEnabled, Paused, Revision)
                VALUES (1, 11, 4, 3, 1, 0, 6);
                INSERT INTO CapturePolicy (WorkspaceId, AccountId, Desired, Applied) VALUES (1, 11, 3, 3);
                INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
                VALUES (1, 11, 30, 30, 3, 200, 'Selected', 'selected', 1),
                       (1, 11, 31, 31, 3, 201, 'Unselected', 'unselected', 0);
                """);
        }

        internal LiveCaptureAuthority Authority { get; } = new(new AccountArchive(1, 11), 4, 3, 6);

        internal IArchiveMetadata Open() => SqliteArchiveDatabase.Open(_root.FullName, _identity, create: false);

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
