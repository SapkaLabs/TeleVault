using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;
using TL;
using WTelegram;
using static TeleVault.Worker.Telegram.TelegramObservationMapper;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    private const int DialogPageSize = 64;
    private DialogPosition? _discoveryPosition;
    private bool _discoveryComplete;
    private readonly ConcurrentDictionary<long, long> _channelAccess = new();
    private readonly ConcurrentDictionary<long, long> _userAccess = new();

    public async Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish)
    {
        if (!restart && _discoveryComplete)
            return false;

        var previous = restart ? null : _discoveryPosition;
        CheckDiscoverySession();
        Messages_DialogsBase response;
        try
        {
            await _client.ConnectAsync();
            response = await _client.Messages_GetDialogs(previous?.Date ?? default, previous?.MessageId ?? 0,
                previous?.Input, DialogPageSize, exclude_pinned: previous is not null);
        }
        catch (RpcException error)
        {
            throw ClassifyDiscoveryRpc(error);
        }
        catch (Exception error) when (error is IOException or SocketException or TimeoutException)
        {
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.Transport);
        }
        catch (Exception error) when (error is WTException or InvalidDataException or CryptographicException)
        {
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.ClientFailure);
        }

        CheckDiscoverySession();
        if (_diagnostics is { } diagnostics)
            TelegramReplyDiagnostics.Dialogs(diagnostics, response);
        if (response is not Messages_Dialogs)
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.UnexpectedReply);

        var chats = ReadDiscoveredChats(response);
        if (!publish(chats))
            throw new TelegramAccountConflictException();
        CachePeerAccess(response);
        // Keep a valid page even when Telegram did not supply a usable continuation.
        var next = AdvanceDialogs(response, previous);
        _discoveryPosition = next;
        _discoveryComplete = next is null;
        return !_discoveryComplete;
    }

    private void CheckDiscoverySession()
    {
        try { _session.ThrowIfSaveFailed(); }
        catch (IOException)
        {
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.SessionStorage);
        }
    }

    internal static TelegramDiscoveryUnavailableException ClassifyDiscoveryRpc(RpcException error) => error switch
    {
        _ when IsFloodWait(error) => new(TelegramDiscoveryProblem.RateLimited, error.Code, error.X),
        _ when IsRevoked(error) || error.Code == 401 => new(TelegramDiscoveryProblem.SessionExpired, error.Code),
        { Message: "OFFSET_PEER_ID_INVALID" } => new(TelegramDiscoveryProblem.CursorUnavailable, error.Code),
        _ => new(TelegramDiscoveryProblem.RpcRejected, error.Code),
    };

    private static DialogPosition? AdvanceDialogs(Messages_DialogsBase response, DialogPosition? previous)
    {
        if (response is not Messages_DialogsSlice)
            return null;
        foreach (var last in response.Dialogs.OfType<Dialog>().Reverse())
        {
            var peer = ReadPeer(last.Peer);
            var message = response.Messages.FirstOrDefault(candidate => candidate.ID == last.TopMessage && ReadPeer(candidate.Peer) == peer);
            var input = response.UserOrChat(last.Peer)?.ToInputPeer();
            if (peer is not null && input is not null && message is not null && message.Date != default && last.TopMessage > 0 &&
                (previous is null || previous.Peer != peer || previous.MessageId != last.TopMessage))
                return new DialogPosition(peer, input, last.TopMessage, message.Date);
        }
        if (response.Dialogs.Length == 0)
            return null;
        throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.CursorUnavailable);
    }

    private void CachePeerAccess(Messages_DialogsBase response)
    {
        if (response is not Messages_Dialogs dialogs)
            return;
        foreach (var channel in dialogs.chats.Values.OfType<Channel>())
        {
            if (channel.id > 0 && channel.access_hash != 0 && !channel.flags.HasFlag(Channel.Flags.min))
                _channelAccess[channel.id] = channel.access_hash;
        }
        foreach (var user in dialogs.users.Values)
        {
            if (user.id > 0 && user.access_hash != 0 && !user.flags.HasFlag(User.Flags.min))
                _userAccess[user.id] = user.access_hash;
        }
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

    private sealed record DialogPosition(TelegramPeer Peer, InputPeer Input, int MessageId, DateTime Date);
}
