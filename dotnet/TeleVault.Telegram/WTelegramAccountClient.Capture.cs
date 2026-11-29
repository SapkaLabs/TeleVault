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
        var state = await ReadCaptureAsync(() => _client.Updates_GetState(), DiagnosticPhase.LiveCommon);
        return new TelegramCommonPosition(state.pts, state.qts, state.seq, state.date);
    }

    public async Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
    {
        var response = await ReadCaptureAsync(() => _client.Updates_GetDifference(saved.Pts, saved.Date, saved.Qts, pts_limit: 128),
            DiagnosticPhase.LiveCommon);
        SignalFolderUpdates(response.OtherUpdates);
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
            var response = await ReadCaptureAsync(() => _client.Updates_GetChannelDifference(channel, filter: null, pts: position, limit: 128),
                DiagnosticPhase.LiveChannel, peerScoped: true);
            if (_diagnostics is { } diagnostics)
                TelegramReplyDiagnostics.Channel(diagnostics, response);
            page = ReadDifference().Channel(response, peer, position);
        }
        else
        {
            var full = await ReadCaptureAsync(() => _client.Channels_GetFullChannel(channel), DiagnosticPhase.LiveChannel, peerScoped: true);
            var topics = full.chats.GetValueOrDefault(peer.Id) is Channel infoChannel && infoChannel.flags.HasFlag(Channel.Flags.forum)
                ? await TelegramForumCatalog.ReadAsync(peer, cursor => ReadCaptureAsync(() =>
                    _client.Messages_GetForumTopics(new InputPeerChannel(peer.Id, accessHash),
                        offset_date: cursor.Date, offset_id: cursor.MessageId, offset_topic: cursor.TopicId,
                        limit: TelegramForumCatalog.PageSize))) : [];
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
            limit: TelegramHistory.PageSize), DiagnosticPhase.History, peerScoped: true);
        if (_diagnostics is { } diagnostics)
            TelegramReplyDiagnostics.History(diagnostics, result);
        var history = new TelegramHistory(new TelegramObservationMapper(_session.ProtectCaptureRecord)).Map(request, result);
        if (request.Before != 0)
            return history;

        Peer peer = request.Peer.Kind switch
        {
            TelegramPeerKind.User => new PeerUser { user_id = request.Peer.Id },
            TelegramPeerKind.Group => new PeerChat { chat_id = request.Peer.Id },
            TelegramPeerKind.Channel => new PeerChannel { channel_id = request.Peer.Id },
            _ => throw new InvalidDataException("Invalid Telegram history peer."),
        };
        var entity = result.UserOrChat(peer);
        var avatar = entity is not null ? await ReadEmbeddedAvatarAsync(entity) : null;
        var (profile, roster) = input switch
        {
            InputPeerChat group => await ReadBasicGroupAsync(request.Peer, group),
            InputPeerChannel channel when entity is Channel group && group.flags.HasFlag(Channel.Flags.megagroup) =>
                (null, await ReadSupergroupRosterAsync(request.Peer, channel)),
            _ => (await ReadProfileAsync(input), null),
        };
        return history with { Profile = profile, Avatar = avatar, Roster = roster };
    }

    private async Task<CapturedPeerProfile?> ReadProfileAsync(InputPeer peer)
    {
        try
        {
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

    private async Task<T> ReadCaptureAsync<T>(Func<Task<T>> command, DiagnosticPhase? requestPhase = null, bool peerScoped = false)
    {
        DiagnosticPhase? phase = DiagnosticPhase.SourceConnection;
        CheckCaptureSession();
        try
        {
            await _client.ConnectAsync();
            phase = requestPhase;
            var response = await command();
            CheckCaptureSession();
            return response;
        }
        catch (RpcException error) when (error.Code == 420 && error.X > 0)
        {
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(error.X), floodWait: true,
                phase: phase, rpcCode: error.Code, rpcReason: WTelegramLibraryLog.ReadRpcReason(error.Code, error.Message));
        }
        catch (RpcException error) when (IsRevoked(error))
        {
            throw new TelegramSourceAuthorizationLostException();
        }
        catch (Exception error) when (error is not (TelegramCaptureUnavailableException or TelegramSourceAuthorizationLostException) &&
            error is (WTException or IOException or SocketException or CryptographicException or RpcException or ObjectDisposedException))
        {
            // The SDK may surface a failed protected-session write through its own exception.
            CheckCaptureSession();
            var rpc = error as RpcException;
            var reason = rpc is null ? null : WTelegramLibraryLog.ReadRpcReason(rpc.Code, rpc.Message);
            var kind = error switch
            {
                RpcException denied when peerScoped && denied.Message is ("CHANNEL_PRIVATE" or "CHANNEL_PUBLIC_GROUP_NA" or "CHAT_FORBIDDEN") =>
                    TelegramCaptureFailureKind.PeerAccess,
                CryptographicException => TelegramCaptureFailureKind.LocalSession,
                WTException or SocketException or ObjectDisposedException => TelegramCaptureFailureKind.ClientConnection,
                IOException when phase == DiagnosticPhase.SourceConnection => TelegramCaptureFailureKind.ClientConnection,
                _ when reason == TelegramRpcReason.ConnectionNotInitialized => TelegramCaptureFailureKind.ClientConnection,
                _ => TelegramCaptureFailureKind.SourceRequest,
            };
            // The SDK already retried this read. Give the affected file a longer wait so other files can advance.
            int delaySeconds = phase == DiagnosticPhase.FileRequest && reason == TelegramRpcReason.RpcTimeout ? 60 : 10;
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(delaySeconds), phase: phase,
                rpcCode: rpc?.Code, rpcReason: reason, kind: kind);
        }
    }

    private void CheckCaptureSession()
    {
        try { _session.ThrowIfSaveFailed(); }
        catch (IOException)
        {
            throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddSeconds(10),
                phase: DiagnosticPhase.SourceConnection, kind: TelegramCaptureFailureKind.ClientSessionWrite);
        }
    }

    private TelegramDifference ReadDifference() => new(new TelegramObservationMapper(_session.ProtectCaptureRecord));
}
