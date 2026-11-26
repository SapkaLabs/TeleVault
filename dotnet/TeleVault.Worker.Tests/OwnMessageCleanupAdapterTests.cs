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
}
