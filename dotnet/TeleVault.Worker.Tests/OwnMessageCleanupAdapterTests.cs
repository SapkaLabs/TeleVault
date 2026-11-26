using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class OwnMessageCleanupAdapterTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OwnMessageCleanupRecheckRequiresTheExactGroupAndExplicitSender(bool supergroup)
    {
        const long user = 510;
        var target = new TelegramPeer(supergroup ? TelegramPeerKind.Channel : TelegramPeerKind.Group, 32);
        Peer Real(long id) => supergroup ? new PeerChannel { channel_id = id } : new PeerChat { chat_id = id };
        var now = DateTimeOffset.Parse("2025-01-15T12:00:04Z");
        Message Row(int id, Peer peer, long sender, int seconds = -1) => new()
        {
            id = id, peer_id = peer, from_id = new PeerUser { user_id = sender },
            date = now.AddSeconds(seconds).UtcDateTime, message = "Synthetic reply",
        };
        var result = WTelegramAccountClient.MapOwnMessageBatch(target, user,
            new(OwnMessagePreviewMode.All, null, now.ToUnixTimeSeconds(), null), [1, 2, 3, 4, 5, 6],
            new Messages_Messages
            {
                messages = [Row(1, Real(32), user), Row(2, Real(33), user), Row(3, Real(32), user + 1),
                    new MessageEmpty { id = 4 }, Row(5, Real(32), user, 0), Row(8, Real(32), user)],
            });
        Assert.AreEqual(OwnMessagePresence.Eligible, result.Messages[1]);
        Assert.AreEqual(OwnMessagePresence.OtherMessage, result.Messages[2]);
        Assert.AreEqual(OwnMessagePresence.OtherMessage, result.Messages[3]);
        Assert.AreEqual(OwnMessagePresence.Absent, result.Messages[4]);
        Assert.AreEqual(OwnMessagePresence.OtherMessage, result.Messages[5]);
        Assert.IsFalse(result.Messages.ContainsKey(6));
        Assert.IsFalse(result.Messages.ContainsKey(8));
    }

    [TestMethod]
    public void BroadcastCleanupRequiresCurrentPostingOrDeletionRights()
    {
        const long user = 510;
        var channel = new Channel { flags = Channel.Flags.broadcast };
        var subscriber = new ChannelParticipantSelf { user_id = user };
        var admin = new ChannelParticipantAdmin { user_id = user, admin_rights = new ChatAdminRights() };
        Assert.IsFalse(WTelegramAccountClient.CanCleanUpChannel(channel, subscriber, user));
        Assert.IsFalse(WTelegramAccountClient.CanCleanUpChannel(channel, admin, user));
        admin.admin_rights.flags = ChatAdminRights.Flags.post_messages;
        Assert.IsTrue(WTelegramAccountClient.CanCleanUpChannel(channel, admin, user));
        admin.admin_rights.flags = ChatAdminRights.Flags.delete_messages;
        Assert.IsTrue(WTelegramAccountClient.CanCleanUpChannel(channel, admin, user));
        Assert.IsFalse(WTelegramAccountClient.CanCleanUpChannel(channel, admin, user + 1));
        Assert.IsTrue(WTelegramAccountClient.CanCleanUpChannel(channel, new ChannelParticipantCreator { user_id = user }, user));
        channel.flags |= Channel.Flags.left;
        Assert.IsFalse(WTelegramAccountClient.CanCleanUpChannel(channel, admin, user));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public async Task DiscoveryAndBatchRecheckAgreeOnOwnMessagesInAChannelOrDirectChat(bool broadcast, bool savedMessages)
    {
        const long user = 510;
        long chat = savedMessages ? user : 32;
        var target = new TelegramPeer(broadcast ? TelegramPeerKind.Channel : TelegramPeerKind.User, chat);
        Peer Destination(long id) => broadcast ? new PeerChannel { channel_id = id } : new PeerUser { user_id = id };
        var now = DateTimeOffset.Parse("2025-01-15T12:00:04Z");
        Message Row(int id, Peer? from, bool outgoing = false, long? destination = null) => new()
        {
            id = id, peer_id = Destination(destination ?? chat), from_id = from,
            date = now.AddSeconds(-1).UtcDateTime, message = "Synthetic message",
            flags = (broadcast ? Message.Flags.post : 0) | (outgoing ? Message.Flags.out_ : 0),
        };

        var rows = new Messages_Messages
        {
            messages = [Row(8, broadcast ? Destination(chat) : null, outgoing: true),
                Row(7, null), Row(6, new PeerUser { user_id = user + 1 }, outgoing: true),
                Row(5, null, outgoing: true, destination: chat + 1), Row(4, new PeerUser { user_id = user }),
                Row(3, broadcast ? Destination(chat + 1) : new PeerChannel { channel_id = chat }, outgoing: true)],
        };
        int[] eligible = savedMessages ? [8, 7, 4] : [8, 4];
        var window = new OwnMessageWindow(OwnMessagePreviewMode.All, null, now.ToUnixTimeSeconds(), null);
        var preview = Assert.IsInstanceOfType<OwnMessageSourcePreview.Read>(await TelegramOwnMessageHistory.ReadAsync(target, user, window,
            false, before => Task.FromResult<Messages_MessagesBase>(before == 0 ? rows : new Messages_Messages { messages = [] }),
            CancellationToken.None, broadcast: broadcast));
        CollectionAssert.AreEqual(eligible, preview.Candidates.Select(item => item.Id).ToArray());

        var recheck = WTelegramAccountClient.MapOwnMessageBatch(target, user, window, [8, 7, 6, 5, 4, 3], rows, broadcast);
        CollectionAssert.AreEqual(eligible, recheck.Messages.Where(item => item.Value == OwnMessagePresence.Eligible)
            .Select(item => item.Key).OrderDescending().ToArray());
        Assert.AreEqual(OwnMessagePresence.OtherMessage, recheck.Messages[6]);
        Assert.AreEqual(OwnMessagePresence.OtherMessage, recheck.Messages[5]);
        Assert.AreEqual(OwnMessagePresence.OtherMessage, recheck.Messages[3]);
    }
}
