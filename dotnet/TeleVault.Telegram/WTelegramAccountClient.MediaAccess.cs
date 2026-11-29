using System.Collections.Concurrent;
using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient : ITelegramChatAccessSource
{
    private readonly ConcurrentDictionary<TelegramPeer, ChatReadProbe> _chatReadProbes = new();

    public TelegramChatReadAccess KnownChatReadAccess(TelegramPeer peer) =>
        _chatReadProbes.TryGetValue(peer, out var probe) ? probe.Read().Access : TelegramChatReadAccess.Unknown;

    public async Task<TelegramChatReadAccess> RefreshChatReadAccessAsync(TelegramPeer peer, ImmutableArray<byte> protectedPeers)
    {
        var probe = _chatReadProbes.GetOrAdd(peer, _ => new());
        await probe.Turn.WaitAsync();
        try
        {
            var prior = probe.Read();
            if (prior.Fresh)
                return prior.Access;
            var access = await ProbeChatReadAccessAsync(peer, protectedPeers);
            return probe.Observe(prior.Version, access);
        }
        finally { probe.Turn.Release(); }
    }

    private async Task<TelegramChatReadAccess> ProbeChatReadAccessAsync(TelegramPeer peer, ImmutableArray<byte> protectedPeers)
    {
        var input = HistoryInput(peer, protectedPeers);
        if (input is null)
        {
            await LearnNextPeerPageAsync();
            input = HistoryInput(peer, protectedPeers);
        }
        if (input is null)
            return TelegramChatReadAccess.Unknown;
        try
        {
            var response = await ReadCaptureAsync(() => _client.Messages_GetHistory(input, limit: 1),
                DiagnosticPhase.FileReferenceRefresh, peerScoped: true);
            return ReadChatAccessReply(peer, response);
        }
        catch (TelegramCaptureUnavailableException error) when (error.Kind == TelegramCaptureFailureKind.PeerAccess)
        {
            return TelegramChatReadAccess.Denied;
        }
        catch (TelegramCaptureUnavailableException error) when (!error.FloodWait &&
            error.Kind == TelegramCaptureFailureKind.SourceRequest && error.RpcCode is 400 or 403 or 406)
        {
            return TelegramChatReadAccess.Unknown;
        }
    }

    private async Task<Messages_MessagesBase> ReadHistoryWithAccessAsync(TelegramPeer peer, Func<Task<Messages_MessagesBase>> read)
    {
        var probe = _chatReadProbes.GetOrAdd(peer, _ => new());
        var prior = probe.Read();
        try
        {
            var response = await ReadCaptureAsync(read, DiagnosticPhase.History, peerScoped: true);
            var access = ReadChatAccessReply(peer, response);
            if (access != TelegramChatReadAccess.Unknown)
                probe.Observe(prior.Version, access);
            return response;
        }
        catch (TelegramCaptureUnavailableException error) when (error.Kind == TelegramCaptureFailureKind.PeerAccess)
        {
            probe.Observe(prior.Version, TelegramChatReadAccess.Denied);
            throw;
        }
    }

    internal static TelegramChatReadAccess ReadChatAccessReply(TelegramPeer peer, Messages_MessagesBase? response)
    {
        if (response is not (Messages_Messages or Messages_MessagesSlice or Messages_ChannelMessages) || response.Messages is null)
            return TelegramChatReadAccess.Unknown;
        // The request itself was scoped. Membership flags and an empty history do not imply denial.
        var target = response switch
        {
            Messages_ChannelMessages channel => channel.chats?.GetValueOrDefault(peer.Id),
            Messages_MessagesSlice slice => slice.chats?.GetValueOrDefault(peer.Id),
            Messages_Messages full => full.chats?.GetValueOrDefault(peer.Id),
            _ => null,
        };
        if ((peer.Kind, target) is (TelegramPeerKind.Group, ChatForbidden) or (TelegramPeerKind.Channel, ChannelForbidden))
            return TelegramChatReadAccess.Denied;
        return TelegramChatReadAccess.Readable;
    }

    private void InvalidateChatReadAccess(Update update)
    {
        TelegramPeer? peer = update switch
        {
            UpdateChannel { channel_id: > 0 } channel => new(TelegramPeerKind.Channel, channel.channel_id),
            UpdateChat { chat_id: > 0 } chat => new(TelegramPeerKind.Group, chat.chat_id),
            UpdateChannelParticipant { channel_id: > 0 } member when member.user_id == _client.UserId =>
                new(TelegramPeerKind.Channel, member.channel_id),
            UpdateChatParticipant { chat_id: > 0 } member when member.user_id == _client.UserId =>
                new(TelegramPeerKind.Group, member.chat_id),
            _ => null,
        };
        if (peer is { } changed && _chatReadProbes.TryGetValue(changed, out var probe))
            probe.Invalidate();
    }

    private sealed class ChatReadProbe
    {
        private readonly Lock _state = new();
        private TelegramChatReadAccess _access;
        private DateTimeOffset _refreshAt;
        private long _version;
        internal SemaphoreSlim Turn { get; } = new(1);

        internal (TelegramChatReadAccess Access, bool Fresh, long Version) Read()
        {
            lock (_state)
            {
                bool fresh = _refreshAt > DateTimeOffset.UtcNow;
                return (fresh ? _access : TelegramChatReadAccess.Unknown, fresh, _version);
            }
        }

        internal TelegramChatReadAccess Observe(long version, TelegramChatReadAccess access)
        {
            lock (_state)
            {
                if (_version != version)
                    return Read().Access;
                _version++;
                _access = access;
                _refreshAt = DateTimeOffset.UtcNow.AddSeconds(access == TelegramChatReadAccess.Unknown ? 5 : 20);
                return access;
            }
        }

        internal void Invalidate()
        {
            lock (_state)
            {
                _version++;
                _refreshAt = default;
            }
        }
    }
}
