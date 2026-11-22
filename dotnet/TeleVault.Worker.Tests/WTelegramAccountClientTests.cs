using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class WTelegramAccountClientTests
{
    [TestMethod]
    public void AdvertisesOnlyTelegramSuppliedResendTiming()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(100);
        var response = new Auth_SentCode
        {
            type = new Auth_SentCodeTypeApp { length = 5 },
            phone_code_hash = "synthetic-token",
            next_type = Auth_CodeType.Sms,
            timeout = 40,
            flags = Auth_SentCode.Flags.has_next_type | Auth_SentCode.Flags.has_timeout,
        };

        Assert.AreEqual(new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms,
            now.AddSeconds(40)), WTelegramAccountClient.ReadPrompt(response, now));

        response.flags = Auth_SentCode.Flags.has_next_type;
        Assert.AreEqual(new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms,
            null), WTelegramAccountClient.ReadPrompt(response, now));

        response.type = new Auth_SentCodeTypeEmailCode { length = 5 };
        Assert.IsNull(WTelegramAccountClient.ReadPrompt(response, now));
    }

    [TestMethod]
    public void ConvertsKnownRpcFailuresToSafeOutcomes()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(100);
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.InvalidCode),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(400, "PHONE_CODE_INVALID"), now));
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.WrongPassword),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(400, "PASSWORD_HASH_INVALID"), now));
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.Wait, now.AddSeconds(19)),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(420, "FLOOD_WAIT_X", 19), now));
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(500, "unrecognized detail"), now));
    }

    [TestMethod]
    public void DialogDiscoveryKeepsUsersAndGroupsWithTheSameNumericIdSeparate()
    {
        var response = new Messages_Dialogs
        {
            dialogs = [new Dialog { peer = new PeerUser { user_id = 123 } }, new Dialog { peer = new PeerChat { chat_id = 123 } }],
            users = new() { [123] = new User { id = 123, first_name = "Synthetic", last_name = "Discussion" } },
            chats = new() { [123] = new Chat { id = 123, title = "Synthetic Discussion" } },
        };
        var discovered = WTelegramAccountClient.ReadDiscoveredChats(response);
        CollectionAssert.AreEqual(new[]
        {
            new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.User, 123), "Synthetic Discussion"),
            new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.Group, 123), "Synthetic Discussion"),
        }, discovered.ToArray());
    }

}
