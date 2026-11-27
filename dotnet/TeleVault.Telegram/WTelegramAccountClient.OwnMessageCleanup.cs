using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    public async Task<OwnMessageBatchRead> InspectOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
        IReadOnlyList<int> ids, ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
    {
        var input = await ResolveOwnMessagePeerAsync(peer, protectedPeers, cancellation);
        if (input is null || _client.UserId != user)
            return new(false, new Dictionary<int, OwnMessagePresence>());

        InputMessage[] requested = ids.Select(id => (InputMessage)new InputMessageID { id = id }).ToArray();
        if (input is InputPeerChannel channelPeer)
        {
            var channel = new InputChannel(channelPeer.channel_id, channelPeer.access_hash);
            if (await ReadCleanupChannelAsync(channel, cancellation) is not { } details || !CanCleanUpChannel(details.Chat))
                return new(false, new Dictionary<int, OwnMessagePresence>());
            var result = await ReadPreviewAsync(() => _client.Channels_GetMessages(channel, requested), cancellation);
            return MapOwnMessageBatch(peer, user, window, ids, result, details.Chat.flags.HasFlag(Channel.Flags.broadcast));
        }

        if (input is InputPeerChat && !await IsBasicGroupMemberAsync(peer.Id, user, cancellation))
            return new(false, new Dictionary<int, OwnMessagePresence>());
        var messages = await ReadPreviewAsync(() => _client.Messages_GetMessages(requested), cancellation);
        return MapOwnMessageBatch(peer, user, window, ids, messages);
    }

    public async Task<OwnMessageBatchSend> RemoveOwnMessagesAsync(TelegramPeer peer, IReadOnlyList<int> ids,
        ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
    {
        try
        {
            var input = await ResolveOwnMessagePeerAsync(peer, protectedPeers, cancellation);
            if (input is null)
                return new(OwnMessageCleanupIssue.AccessChanged);
            return await ReadPreviewAsync(async () =>
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    if (input is InputPeerChannel channel)
                        await _client.Channels_DeleteMessages(new InputChannel(channel.channel_id, channel.access_hash), ids.ToArray());
                    else
                        await _client.Messages_DeleteMessages(ids.ToArray(), revoke: input is not InputPeerSelf);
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

    internal static OwnMessageBatchRead MapOwnMessageBatch(TelegramPeer peer, long user, OwnMessageWindow window,
        IReadOnlyList<int> ids, Messages_MessagesBase response, bool broadcast = false)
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
            if (actualPeer != peer || row is not Message message || !TelegramOwnMessageHistory.IsOwnMessage(message, peer, user, broadcast))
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
