using System.Net.Sockets;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;
using TL;
using WTelegram;

namespace TeleVault.Worker.Telegram;

internal sealed class TelegramDiscoveryUnavailableException() : IOException("Telegram chat discovery is unavailable. Try again.");

internal sealed partial class WTelegramAccountClient
{
    private const int DialogPageSize = 64;
    private DialogPosition? _discoveryPosition;
    private bool _discoveryComplete;

    public async Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish)
    {
        if (!restart && _discoveryComplete)
            return false;

        var previous = restart ? null : _discoveryPosition;
        Messages_DialogsBase response;
        try
        {
            _session.ThrowIfSaveFailed();
            await _client.ConnectAsync();
            response = await _client.Messages_GetDialogs(previous?.Date ?? default, previous?.MessageId ?? 0,
                previous?.Input, DialogPageSize, exclude_pinned: previous is not null);
            _session.ThrowIfSaveFailed();
        }
        catch (Exception error) when (error is RpcException or WTException or IOException or SocketException or CryptographicException)
        {
            throw new TelegramDiscoveryUnavailableException();
        }

        if (response is not Messages_Dialogs)
            throw new TelegramDiscoveryUnavailableException();

        var dialogs = response.Dialogs.OfType<Dialog>().ToArray();
        var chats = ReadDiscoveredChats(response);
        DialogPosition? next = null;
        if (response is Messages_DialogsSlice && dialogs.Length != 0)
        {
            var last = dialogs[^1];
            var peer = ReadPeer(last.Peer);
            var message = response.Messages.FirstOrDefault(candidate => candidate.ID == last.TopMessage && ReadPeer(candidate.Peer) == peer);
            var input = response.UserOrChat(last.Peer)?.ToInputPeer();
            if (peer is null || input is null || message is null || last.TopMessage <= 0 || message.Date == default ||
                previous is { } offset && offset.Peer == peer && offset.MessageId == last.TopMessage)
                throw new TelegramDiscoveryUnavailableException();
            next = new DialogPosition(peer, input, last.TopMessage, message.Date);
        }

        if (!publish(chats))
            throw new TelegramAccountConflictException();
        _discoveryPosition = next;
        _discoveryComplete = next is null;
        return !_discoveryComplete;
    }

    internal static IReadOnlyList<DiscoveredTelegramChat> ReadDiscoveredChats(Messages_DialogsBase response)
    {
        var chats = new List<DiscoveredTelegramChat>();
        foreach (var dialog in response.Dialogs.OfType<Dialog>())
        {
            if (ReadPeer(dialog.Peer) is not { } peer)
                continue;
            string? name = response.UserOrChat(dialog.Peer) switch
            {
                User { IsActive: true } user => UserName(user),
                ChatBase { IsActive: true } chat => chat.Title,
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(name))
                chats.Add(new DiscoveredTelegramChat(peer, name));
        }
        return chats;
    }

    private static string? UserName(User user)
    {
        string name = $"{user.first_name} {user.last_name}".Trim();
        return name.Length == 0 ? user.MainUsername : name;
    }

    private static TelegramPeer? ReadPeer(Peer? peer) => peer switch
    {
        PeerUser { user_id: > 0 } user => new TelegramPeer(TelegramPeerKind.User, user.user_id),
        PeerChat { chat_id: > 0 } chat => new TelegramPeer(TelegramPeerKind.Group, chat.chat_id),
        PeerChannel { channel_id: > 0 } channel => new TelegramPeer(TelegramPeerKind.Channel, channel.channel_id),
        _ => null,
    };

    private sealed record DialogPosition(TelegramPeer Peer, InputPeer Input, int MessageId, DateTime Date);
}
