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

    public T UseKnownChatReadAccess<T>(TelegramPeer peer, Func<TelegramChatReadAccess, T> use) =>
        _chatReadProbes.GetOrAdd(peer, _ => new()).Use(use);

    public T UseLatestChatReadAccess<T>(TelegramPeer peer, Func<TelegramChatReadAccess, T> use) =>
        _chatReadProbes.GetOrAdd(peer, _ => new()).UseLatest(use);

    public async Task<TelegramChatReadAccess> RefreshChatReadAccessAsync(TelegramPeer peer, ImmutableArray<byte> protectedPeers)
    {
        var probe = _chatReadProbes.GetOrAdd(peer, _ => new());
        if (!probe.Turn.Wait(0))
            return probe.Read().Access;
        try
        {
            var prior = probe.Read();
            if (prior.Fresh)
                return prior.Access;
            long request = probe.BeginRequest();
            var access = await ProbeChatReadAccessAsync(peer, protectedPeers);
            return probe.Observe(request, access);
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
        long request = probe.BeginRequest();
        try
        {
            var response = await ReadCaptureAsync(read, DiagnosticPhase.History, peerScoped: true);
            var access = ReadChatAccessReply(peer, response);
            if (access != TelegramChatReadAccess.Unknown)
                probe.Observe(request, access);
            return response;
        }
        catch (TelegramCaptureUnavailableException error) when (error.Kind == TelegramCaptureFailureKind.PeerAccess)
        {
            probe.Observe(request, TelegramChatReadAccess.Denied);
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

    internal sealed class ChatReadProbe(TimeProvider? clock = null)
    {
        private readonly Lock _state = new();
        private TelegramChatReadAccess _access;
        private TelegramChatReadAccess _latest;
        private DateTimeOffset _refreshAt;
        private long _issued;
        private long _observed;
        private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();
        internal SemaphoreSlim Turn { get; } = new(1);

        internal (TelegramChatReadAccess Access, bool Fresh) Read()
        {
            lock (_state)
                return ReadCurrent();
        }

        // No await or Telegram request is allowed under the evidence permit. The callback admits a short archive write.
        internal T Use<T>(Func<TelegramChatReadAccess, T> use)
        {
            lock (_state)
                return use(ReadCurrent().Access);
        }

        internal T UseLatest<T>(Func<TelegramChatReadAccess, T> use)
        {
            lock (_state)
                return use(_latest);
        }

        internal long BeginRequest()
        {
            lock (_state)
                return ++_issued;
        }

        internal TelegramChatReadAccess Observe(long request, TelegramChatReadAccess access)
        {
            lock (_state)
            {
                if (request <= _observed)
                    return ReadCurrent().Access;
                _observed = request;
                _access = access;
                if (access != TelegramChatReadAccess.Unknown)
                    _latest = access;
                _refreshAt = Now.AddSeconds(access == TelegramChatReadAccess.Unknown ? 5 : 20);
                return access;
            }
        }

        internal void Invalidate()
        {
            lock (_state)
            {
                _observed = ++_issued;
                _latest = TelegramChatReadAccess.Unknown;
                _refreshAt = default;
            }
        }

        internal void InvalidateEvidenceThrough(long request)
        {
            lock (_state)
            {
                if (request < _observed)
                    return;
                // A file-specific reply refreshes the cache without changing authoritative chat evidence.
                _refreshAt = default;
            }
        }

        private (TelegramChatReadAccess Access, bool Fresh) ReadCurrent()
        {
            bool fresh = _refreshAt > Now;
            return (fresh ? _access : TelegramChatReadAccess.Unknown, fresh);
        }
    }
}
