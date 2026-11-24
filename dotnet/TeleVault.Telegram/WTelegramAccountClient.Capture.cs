using System.Collections.Immutable;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Worker.Storage;
using TL;
using WTelegram;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    private DialogPosition? _peerLookup;
    private readonly SemaphoreSlim _peerLookupTurn = new(1, 1);

    public async Task<TelegramCommonPosition> ReadCommonPositionAsync()
    {
        var state = await ReadCaptureAsync(() => _client.Updates_GetState());
        return new TelegramCommonPosition(state.pts, state.qts, state.seq, state.date);
    }

    public async Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
    {
        var response = await ReadCaptureAsync(() => _client.Updates_GetDifference(saved.Pts, saved.Date, saved.Qts, pts_limit: 128));
        if (_diagnostics is { } diagnostics)
            TelegramReplyDiagnostics.Common(diagnostics, response);
        return ReadDifference().Common(response, saved);
    }

    public async Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer peer, int? saved, ImmutableArray<byte> peers)
    {
        var known = ReadProtectedChannels(peers);
        if (!_channelAccess.TryGetValue(peer.Id, out long accessHash) && !known.TryGetValue(peer.Id, out accessHash))
        {
            await LearnNextPeerPageAsync();
            if (!_channelAccess.TryGetValue(peer.Id, out accessHash))
                return _peerLookup is null ? new TelegramChannelRead(new(null, [], false, CaptureCoverage.Unverified), peers) : null;
        }

        var channel = new InputChannel(peer.Id, accessHash);
        TelegramDifferencePage<int> page;
        if (saved is { } position)
        {
            var response = await ReadCaptureAsync(() => _client.Updates_GetChannelDifference(channel, filter: null, pts: position, limit: 128));
            if (_diagnostics is { } diagnostics)
                TelegramReplyDiagnostics.Channel(diagnostics, response);
            page = ReadDifference().Channel(response, peer, position);
        }
        else
        {
            var full = await ReadCaptureAsync(() => _client.Channels_GetFullChannel(channel));
            var topics = full.chats.GetValueOrDefault(peer.Id) is Channel infoChannel && infoChannel.flags.HasFlag(Channel.Flags.forum)
                ? await ReadForumTopicsAsync(peer, accessHash) : [];
            if (full.full_chat is ChannelFull profile)
                topics = [new PeerProfileObservation(peer, new(ClipBio(profile.about),
                    profile.flags.HasFlag(ChannelFull.Flags.has_participants_count) && profile.participants_count >= 0
                        ? profile.participants_count : null)), .. topics];
            page = new TelegramDifferencePage<int>(full.full_chat is ChannelFull { pts: > 0 } info ? info.pts : null,
                topics, false, CaptureCoverage.Unverified);
        }

        if (!known.TryGetValue(peer.Id, out long stored) || stored != accessHash)
        {
            known[peer.Id] = accessHash;
            var data = _session.ProtectCaptureRecord(TelegramCaptureSecret.PeerCache, JsonSerializer.SerializeToUtf8Bytes(known));
            peers = [.. "TVP1"u8, .. data];
        }
        return new TelegramChannelRead(page, peers);
    }

    private async Task<ImmutableArray<CaptureInput>> ReadForumTopicsAsync(TelegramPeer peer, long accessHash)
    {
        try
        {
            var reply = await ReadCaptureAsync(() => _client.Messages_GetForumTopics(new InputPeerChannel(peer.Id, accessHash), limit: 100));
            return [.. reply.topics.OfType<ForumTopic>().Where(topic => topic.id > 0 &&
                    (topic.peer is null || TelegramObservationMapper.ReadPeer(topic.peer) == peer)).Take(100).Select(topic => (CaptureInput)new ForumTopicObservation(peer,
                new CapturedForumTopic(topic.id, topic.title?.Length > 512 ? topic.title[..512] : topic.title,
                    topic.icon_color is >= 0 and <= 0xFFFFFF ? topic.icon_color : null,
                    topic.icon_emoji_id > 0 ? topic.icon_emoji_id : 0,
                    topic.flags.HasFlag(ForumTopic.Flags.closed), topic.flags.HasFlag(ForumTopic.Flags.pinned))))];
        }
        catch (TelegramCaptureUnavailableException error) when (!error.FloodWait)
        {
            // Missing catalog metadata must not stop message capture.
            return [];
        }
    }

    public async Task<TelegramHistoryPage> ReadHistoryAsync(TelegramHistoryRequest request, ImmutableArray<byte> peers)
    {
        InputPeer? input = HistoryInput(request.Peer, peers);
        for (int page = 0; input is null && page < 8; page++)
        {
            await LearnNextPeerPageAsync();
            input = HistoryInput(request.Peer, peers);
            if (_peerLookup is null)
                break;
        }
        if (input is null)
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(10));
        var result = await ReadCaptureAsync(() => _client.Messages_GetHistory(input, offset_id: request.Before,
            limit: TelegramHistory.PageSize));
        if (_diagnostics is { } diagnostics)
            TelegramReplyDiagnostics.History(diagnostics, result);
        var history = new TelegramHistory(new TelegramObservationMapper(_session.ProtectCaptureRecord)).Map(request, result);
        return request.Before == 0 && input is not InputPeerChannel
            ? history with { Profile = await ReadProfileAsync(input) } : history;
    }

    private async Task<CapturedPeerProfile?> ReadProfileAsync(InputPeer peer)
    {
        try
        {
            if (peer is InputPeerChat group)
            {
                var result = await ReadCaptureAsync(() => _client.Messages_GetFullChat(group.chat_id));
                return result.full_chat is ChatFull full ? new(ClipBio(full.about),
                    full.participants is ChatParticipants participants ? participants.participants.Length : null) : null;
            }
            InputUserBase? user = peer switch
            {
                InputPeerUser direct => new InputUser(direct.user_id, direct.access_hash),
                InputPeerSelf => new InputUserSelf(),
                _ => null,
            };
            if (user is null) return null;
            var profile = await ReadCaptureAsync(() => _client.Users_GetFullUser(user));
            return new(ClipBio(profile.full_user.about), null);
        }
        catch (TelegramCaptureUnavailableException error) when (!error.FloodWait)
        {
            return null;
        }
    }

    private static string? ClipBio(string? bio) => bio is { Length: > 4096 } ? bio[..4096] : bio;

    private InputPeer? HistoryInput(TelegramPeer peer, ImmutableArray<byte> protectedPeers) => peer.Kind switch
    {
        TelegramPeerKind.Group => new InputPeerChat(peer.Id),
        TelegramPeerKind.User when peer.Id == _client.UserId => new InputPeerSelf(),
        TelegramPeerKind.User when _userAccess.TryGetValue(peer.Id, out long access) => new InputPeerUser(peer.Id, access),
        TelegramPeerKind.Channel when _channelAccess.TryGetValue(peer.Id, out long access) ||
            ReadProtectedChannels(protectedPeers).TryGetValue(peer.Id, out access) => new InputPeerChannel(peer.Id, access),
        _ => null,
    };

    private async Task LearnNextPeerPageAsync()
    {
        var previous = _peerLookup;
        await _peerLookupTurn.WaitAsync();
        try
        {
            if (_peerLookup != previous)
                return;
            var dialogs = await ReadCaptureAsync(() => _client.Messages_GetDialogs(previous?.Date ?? default,
                previous?.MessageId ?? 0, previous?.Input, DialogPageSize, exclude_pinned: previous is not null));
            if (dialogs is not Messages_Dialogs)
                throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(10));
            CachePeerAccess(dialogs);
            _peerLookup = AdvanceDialogs(dialogs, previous);
        }
        finally { _peerLookupTurn.Release(); }
    }

    private Dictionary<long, long> ReadProtectedChannels(ImmutableArray<byte> peers)
    {
        if (!peers.AsSpan().StartsWith("TVP1"u8))
            return [];
        byte[] plain;
        try { plain = _session.ReadCaptureRecord(TelegramCaptureSecret.PeerCache, peers[4..]); }
        catch (CryptographicException) { return []; }
        try
        {
            return JsonSerializer.Deserialize<Dictionary<long, long>>(plain) ?? throw new InvalidDataException("Invalid Telegram peer cache.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid Telegram peer cache.", error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private async Task<T> ReadCaptureAsync<T>(Func<Task<T>> command)
    {
        try
        {
            _session.ThrowIfSaveFailed();
            await _client.ConnectAsync();
            var response = await command();
            _session.ThrowIfSaveFailed();
            return response;
        }
        catch (RpcException error) when (error.Code == 420 && error.X > 0)
        {
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(error.X), floodWait: true);
        }
        catch (RpcException error) when (IsRevoked(error))
        {
            throw new TelegramSourceAuthorizationLostException();
        }
        catch (Exception error) when (error is WTException or IOException or SocketException or CryptographicException or RpcException)
        {
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(10));
        }
    }

    private TelegramDifference ReadDifference() => new(new TelegramObservationMapper(_session.ProtectCaptureRecord));
}
