using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public abstract class ArchiveProviderContract
{
    private static readonly TelegramPeer Source = new(TelegramPeerKind.Channel, 1001);
    private static readonly ArchiveIdentity Identity = new("0189b58fd798411da3454ddb4d17ac90");
    private protected abstract IArchiveMetadata Open(string directory, ArchiveIdentity identity, bool create);
    private protected abstract void PrepareEmptyDatabase(string directory);

    [TestMethod]
    public void EmptyDatabaseMigratesAndReopensWithItsCommittedCheckpoint()
    {
        using var fixture = new ContractDirectory();
        PrepareEmptyDatabase(fixture.Path);
        AccountArchive scope;
        using (var archive = Open(fixture.Path, Identity, true))
        {
            var live = Connect(archive, "Synthetic account", 1001);
            scope = live.Authority.Scope;
            Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(Batch(live, 0, Observe(1, 1, "first"))));
        }
        using var reopened = Open(fixture.Path, Identity, false);
        var checkpoint = reopened.ReadLiveResume(scope);
        Assert.AreEqual(1L, checkpoint.Receipt);
        CollectionAssert.AreEqual(new byte[] { 42 }, checkpoint.Position.ToArray());
    }

    [TestMethod]
    public void TimelineUsesSourceOrderAndHistoryKeepsTheCaptureOrder()
    {
        using var fixture = new ContractDirectory();
        using var archive = Open(fixture.Path, Identity, true);
        var live = Connect(archive, "Synthetic account", 1001);
        var batch = Batch(live, 0, Observe(4, 1, "four"), Observe(1, 2, "first"),
            Observe(1, 3, "edit"), Observe(1, 4, "first"));
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(batch));
        var scope = live.Authority.Scope;
        var timeline = archive.ReadReaderTimeline(scope, live.Chat, new(ReaderTimelinePage.Latest));
        CollectionAssert.AreEqual(new long[] { 1, 4 }, timeline.Rows.Select(row => row.Anchor.Message).ToArray());
        var history = archive.ReadReaderHistory(scope, new(live.Chat, 1), null);
        CollectionAssert.AreEqual(new[] { "first", "edit", "first" }, history.Revisions.Select(row => row.Text).ToArray());
    }

    [TestMethod]
    public void ReplayingCommittedBatchDoesNotCreateWorkHistoryOrNotifications()
    {
        using var fixture = new ContractDirectory();
        var delivery = Guid.NewGuid();
        ConnectedArchive live;
        LiveCaptureBatch batch;
        ArchiveCursor committed;
        using (var archive = Open(fixture.Path, Identity, true))
        {
            live = Connect(archive, "Synthetic account", 1001);
            batch = Batch(live, 0, Observe(1, 1, "original", media: true)) with { Delivery = delivery };
            Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(batch));
            committed = archive.ReadArchiveCursor(1);
        }

        using var reopened = Open(fixture.Path, Identity, false);
        var scope = live.Authority.Scope;
        Assert.AreEqual(CaptureCommit.AlreadyCommitted, reopened.CommitLive(batch));
        Assert.AreEqual(committed, reopened.ReadArchiveCursor(1));
        Assert.HasCount(1, reopened.ReadReaderHistory(scope, new(live.Chat, 1), null).Revisions);
        Assert.HasCount(1, reopened.ReadArchiveJobs(1, scope.AccountId, 0).Where(job => job.Kind == ArchiveJobKind.Media).ToArray());
    }

    [TestMethod]
    public void SearchCountsAndSnippetsUseTheAccountScopeAcrossProjectionRebuild()
    {
        using var fixture = new ContractDirectory();
        using var archive = Open(fixture.Path, Identity, true);
        var first = Connect(archive, "Synthetic first", 1001);
        var second = Connect(archive, "Synthetic second", 1002);
        Assert.AreEqual(first.Chat, second.Chat);
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(Batch(first, 0, Observe(1, 1, "first pebble"))));
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(Batch(second, 0,
            Observe(1, 1, "second pebble"), Observe(2, 2, "private pebble"))));
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(Batch(first, 1,
            new MessageObservation(Source, 1, new(Source.Id, 2), [4], new DeletedMessage()))));

        var scope = first.Authority.Scope;
        var before = archive.SearchReader(scope, new("pebble", first.Chat));
        Assert.AreEqual(1L, before.MessageCount);
        var hit = before.Messages.Single();
        Assert.IsTrue(hit.Deleted);
        Assert.AreEqual("first pebble", hit.Text);
        archive.RebuildProjections(scope);

        var after = archive.SearchReader(scope, new("pebble", first.Chat));
        Assert.AreEqual(1L, after.MessageCount);
        Assert.AreEqual(hit, after.Messages.Single());
        Assert.AreEqual(2L, archive.SearchReader(second.Authority.Scope, new("pebble")).MessageCount);
        Assert.HasCount(2, archive.ReadReaderHistory(scope, new(first.Chat, 1), null).Revisions);
    }

    [TestMethod]
    public void PolicyConflictsAndStaleGenerationAndAttemptsCannotCommit()
    {
        using var fixture = new ContractDirectory();
        using var archive = Open(fixture.Path, Identity, true);
        var live = Connect(archive, "Synthetic account", 1001);
        var scope = live.Authority.Scope;
        var first = archive.TryClaimTelegramHistory(live.Authority)!;
        Assert.IsNotNull(first);
        archive.SuspendBulkWork(scope);
        var second = archive.TryClaimTelegramHistory(live.Authority)!;
        Assert.IsNotNull(second);
        Assert.AreNotEqual(first.Attempt, second.Attempt);
        Assert.IsFalse(archive.TryCommitTelegramHistory(first, new(first.Request, 0, 0, [])));

        Assert.IsNull(archive.TrySetTelegramSelection(scope, 0, [new(live.Chat, false)]));
        Assert.IsTrue(archive.ReadTelegramCatalog(scope, 0, "").Chats.Single().Selected);

        var account = archive.ReadTelegramAccount(scope)!;
        Assert.IsNotNull(archive.TrySaveTelegramAuthorization(account, account.Authorization with { Generation = 2 }));
        Assert.IsFalse(archive.TryCommitTelegramHistory(second, new(second.Request, 0, 0, [])));
        Assert.AreEqual(CaptureCommit.Fenced, archive.CommitLive(Batch(live, 0, Observe(1, 1, "stale"))));
        Assert.AreEqual(0L, archive.ReadLiveResume(scope).Receipt);
    }

    private static ConnectedArchive Connect(IArchiveMetadata archive, string name, long telegramUser)
    {
        Guid registration = archive.ReadTelegramRegistration(1) ?? Guid.NewGuid();
        Assert.IsTrue(archive.TrySaveTelegramRegistration(1, archive.ReadTelegramRegistration(1), registration));
        var account = archive.CreateTelegramAccount(1, name);
        Assert.IsNotNull(archive.TrySaveTelegramAuthorization(account, account.Authorization with
        {
            Generation = 1,
            TelegramUser = telegramUser,
            Registration = registration,
            Phase = new TelegramAccountPhase.Connected(false),
        }));
        var authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new(Source, "Synthetic chat")]));
        long chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single().Id;
        Assert.AreEqual(1, archive.TrySetTelegramSelection(account.Scope, 0, [new(chat, true)])?.Desired);
        return new(archive.ReadTelegramLivePlan(account.Scope)!.Authority, chat);
    }

    private static MessageObservation Observe(int message, int pts, string text, bool media = false) =>
        new(Source, message, new(Source.Id, pts), [.. Encoding.UTF8.GetBytes(text)], new PresentMessage(text,
            media ? [new(CapturedMediaKind.Document, 1001, null, "synthetic.bin", 4, [1])] : []));

    private static LiveCaptureBatch Batch(ConnectedArchive archive, long previous, params System.Collections.Immutable.ImmutableArray<CaptureInput> inputs) =>
        new(archive.Authority, previous, Guid.NewGuid(), new([42], []), inputs);

    private sealed record ConnectedArchive(LiveCaptureAuthority Authority, long Chat);

    private sealed class ContractDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("TeleVault-provider-contract-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}

[TestClass]
public sealed class SqliteArchiveProviderContractTests : ArchiveProviderContract
{
    private protected override void PrepareEmptyDatabase(string directory) =>
        File.Create(Path.Combine(directory, "archive.sqlite3")).Dispose();

    private protected override IArchiveMetadata Open(string directory, ArchiveIdentity identity, bool create) =>
        SqliteArchiveDatabase.Open(directory, identity, create);
}
