using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    public async Task<OwnMessageBatchRead> InspectOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
        IReadOnlyList<int> ids, ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
    {
        InputMessage[] requested = ids.Select(id => (InputMessage)new InputMessageID { id = id }).ToArray();
        Messages_MessagesBase result;
        if (peer.Kind == TelegramPeerKind.Group)
        {
            if (!await IsBasicGroupMemberAsync(peer.Id, user, cancellation))
                return new(false, new Dictionary<int, OwnMessagePresence>());
            result = await ReadPreviewAsync(() => _client.Messages_GetMessages(requested), cancellation);
        }
        else
        {
            var channel = await ResolveCleanupChannel(peer, protectedPeers, cancellation);
            if (channel is null || !await IsSupergroupMemberAsync(channel, user, cancellation))
                return new(false, new Dictionary<int, OwnMessagePresence>());
            result = await ReadPreviewAsync(() => _client.Channels_GetMessages(channel, requested), cancellation);
        }
        return MapOwnMessageBatch(peer, user, window, ids, result);
    }

    public async Task<OwnMessageBatchSend> RemoveOwnMessagesAsync(TelegramPeer peer, IReadOnlyList<int> ids,
        ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
    {
        var channel = peer.Kind == TelegramPeerKind.Channel
            ? await ResolveCleanupChannel(peer, protectedPeers, cancellation) : null;
        if (channel is null && peer.Kind != TelegramPeerKind.Group)
            return new(OwnMessageCleanupIssue.AccessChanged);
        try
        {
            return await ReadPreviewAsync(async () =>
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    if (channel is not null)
                        await _client.Channels_DeleteMessages(channel, ids.ToArray());
                    else
                        await _client.Messages_DeleteMessages(ids.ToArray(), revoke: true);
                    return new OwnMessageBatchSend();
                }
                catch (RpcException error) when (error.Message is "MESSAGE_DELETE_FORBIDDEN" or "CHAT_ADMIN_REQUIRED"
                    or "CHANNEL_PRIVATE" or "CHANNEL_INVALID")
                {
                    return new OwnMessageBatchSend(OwnMessageCleanupIssue.TelegramRefused);
                }
            }, cancellation);
        }
        catch (TelegramCaptureUnavailableException error)
        {
            return error.FloodWait ? new(OwnMessageCleanupIssue.RateLimited, error.RetryAt) : new(OwnMessageCleanupIssue.Unverified);
        }
    }

    private async Task<InputChannel?> ResolveCleanupChannel(TelegramPeer peer, ImmutableArray<byte> protectedPeers,
        CancellationToken cancellation)
    {
        if (peer.Kind != TelegramPeerKind.Channel)
            return null;
        var input = HistoryInput(peer, protectedPeers);
        for (int i = 0; input is null && i < 8; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            await LearnNextPeerPageAsync();
            input = HistoryInput(peer, protectedPeers);
            if (_peerLookup is null)
                break;
        }
        return input is InputPeerChannel channel ? new InputChannel(channel.channel_id, channel.access_hash) : null;
    }

    internal static OwnMessageBatchRead MapOwnMessageBatch(TelegramPeer peer, long user, OwnMessageWindow window,
        IReadOnlyList<int> ids, Messages_MessagesBase response)
    {
        Dictionary<int, OwnMessagePresence> found = [];
        if (response is not (Messages_Messages or Messages_MessagesSlice or Messages_ChannelMessages) ||
            response.Messages is not { } messages)
            return new(true, found);
        var requested = ids.ToHashSet();
        foreach (var group in messages.Where(message => requested.Contains(message.ID)).GroupBy(message => message.ID))
        {
            var rows = group.ToArray();
            if (rows is not [var row])
                continue;
            var actualPeer = TelegramObservationMapper.ReadPeer(row.Peer);
            if (row is MessageEmpty && (row.Peer is null || actualPeer == peer))
            {
                found.Add(row.ID, OwnMessagePresence.Absent);
                continue;
            }
            if (actualPeer != peer || row is not Message message || !TelegramOwnMessageHistory.IsPersonallyAuthored(message, user))
            {
                found.Add(row.ID, OwnMessagePresence.OtherMessage);
                continue;
            }
            if (message.date <= DateTime.UnixEpoch)
                continue;
            long sent = new DateTimeOffset(DateTime.SpecifyKind(message.date, DateTimeKind.Utc)).ToUnixTimeSeconds();
            found.Add(row.ID, sent < window.From || sent >= window.Before
                ? OwnMessagePresence.OtherMessage : OwnMessagePresence.Eligible);
        }
        return new(true, found);
    }
}
