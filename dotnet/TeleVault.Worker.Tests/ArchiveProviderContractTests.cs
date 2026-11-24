using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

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
    [DataRow(64)]
    [DataRow(65)]
    public void DiscoverySavesEveryChatEvenWhenAReplyExceedsTheRequestedPageSize(int chatCount)
    {
        using var fixture = new ContractDirectory();
        using var archive = Open(fixture.Path, Identity, true);
        var live = Connect(archive, "Synthetic account", 1001);
        // The live 65-chat reply yielded 13 people, one group and 51 channels.
        // These identities and titles are generated independently of the live archive.
        var users = Enumerable.Range(1, chatCount - 52)
            .ToDictionary(id => (long)id, id => new User { id = id, first_name = $"Synthetic person {id}" });
        var entities = Enumerable.Range(2, 51)
            .ToDictionary(id => (long)id, id => (ChatBase)new Channel { id = id, title = $"Synthetic channel {id}" });
        entities.Add(1, new Chat { id = 1, title = "Synthetic group" });
        var reply = new Messages_DialogsSlice
        {
            users = users,
            chats = entities,
            dialogs =
            [
                .. users.Keys.Select(id => new Dialog { peer = new PeerUser { user_id = id } }),
                new Dialog { peer = new PeerChat { chat_id = 1 } },
                .. entities.Keys.Where(id => id != 1).Select(id => new Dialog { peer = new PeerChannel { channel_id = id } }),
            ],
        };
        for (int index = 0; index < 2; index++)
            ((Dialog)reply.dialogs[index]).flags = Dialog.Flags.pinned;
        reply.messages = reply.dialogs.Cast<Dialog>().Select((dialog, index) =>
        {
            dialog.top_message = index + 1;
            return (MessageBase)new Message
            {
                id = dialog.top_message, peer_id = dialog.Peer,
                date = DateTime.UnixEpoch.AddDays(1), message = "Synthetic top message",
            };
        }).ToArray();
        var chats = WTelegramAccountClient.ReadDiscoveredChats(reply);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(live.Authority, chats));
        var catalog = archive.ReadTelegramCatalog(live.Authority.Scope, 0, "Synthetic");
        var discovered = catalog.Chats.Where(chat => chat.Id != live.Chat).ToArray();
        Assert.HasCount(chatCount, discovered);
        CollectionAssert.AreEqual(chats.Select(chat => chat.Peer).ToArray(), discovered.Select(chat => chat.Peer).ToArray());
        Assert.IsTrue(discovered.All(chat => !chat.Selected));

        var before = archive.ReadArchiveCursor(live.Authority.Scope.WorkspaceId);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(live.Authority, chats));
        Assert.AreEqual(before, archive.ReadArchiveCursor(live.Authority.Scope.WorkspaceId));
    }

    [TestMethod]
    public void LiveRepliesArchiveNewMessagesFromEachSelectedChatType()
    {
        using var fixture = new ContractDirectory();
        using var archive = Open(fixture.Path, Identity, true);
        var live = Connect(archive, "Synthetic account", 1001);
        var scope = live.Authority.Scope;
        var person = new TelegramPeer(TelegramPeerKind.User, 41);
        var group = new TelegramPeer(TelegramPeerKind.Group, 41);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(live.Authority, [new(person, "Synthetic person"), new(group, "Synthetic group")]));
        var chats = archive.ReadTelegramCatalog(scope, 0, "").Chats;
        Assert.IsNotNull(archive.TrySetTelegramSelection(scope, 1, chats.Where(chat => !chat.Selected)
            .Select(chat => new TelegramSelectionEdit(chat.Id, true)).ToArray()));
        live = live with { Authority = archive.ReadTelegramLivePlan(scope)!.Authority };

        var date = DateTime.UnixEpoch.AddDays(1);
        var mapper = new TelegramDifference(new TelegramObservationMapper((purpose, _) => [(byte)purpose]));
        var common = mapper.Common(new Updates_Difference
        {
            new_messages =
            [
                new Message { id = 1, peer_id = new PeerUser { user_id = person.Id }, message = "Synthetic direct message", date = date },
                new Message { id = 1, peer_id = new PeerChat { chat_id = group.Id }, message = "Synthetic group message", date = date },
            ],
            other_updates = [],
            state = new Updates_State { pts = 2, seq = 2, date = date },
        }, new TelegramCommonPosition(1, 0, 1, date));
        var channel = mapper.Channel(new Updates_ChannelDifference
        {
            pts = 2,
            new_messages =
            [
                new Message { id = 1, peer_id = new PeerChannel { channel_id = Source.Id }, message = "Synthetic channel message", date = date },
            ],
            other_updates = [],
        }, Source, 1);

        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(Batch(live, 0, common.Inputs)));
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(Batch(live, 1, channel.Inputs)));
        foreach (var chat in chats)
        {
            var row = archive.ReadReaderTimeline(scope, chat.Id, new(ReaderTimelinePage.Latest)).Rows.Single();
            Assert.AreEqual(1L, row.Anchor.Message);
        }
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
