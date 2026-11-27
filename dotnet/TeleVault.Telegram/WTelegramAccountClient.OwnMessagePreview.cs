using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;
using WTelegram;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    public async Task<OwnMessageSourcePreview> PreviewOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
        ImmutableArray<byte> protectedPeers, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
    {
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (await ReadCaptureAsync(() => _client.Users_GetUsers([new InputUserSelf()])) is not [User self] || self.id != user)
                return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable);
            var input = await ResolveOwnMessagePeerAsync(peer, protectedPeers, cancellation);
            return input switch
            {
                InputPeerChat group => await ReadOwnMessageChatPreview(group, peer, user, window, limitedHistory: false,
                    cancellation, report, () => IsBasicGroupMemberAsync(peer.Id, user, cancellation)),
                InputPeerChannel channel => await ReadOwnMessageChannelPreview(channel, peer, user, window, cancellation, report),
                InputPeerUser or InputPeerSelf => await ReadOwnMessageChatPreview(input, peer, user, window, limitedHistory: false,
                    cancellation, report),
                _ => new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.UnsupportedGroup),
            };
        }
        catch (TelegramCaptureUnavailableException error)
        {
            return error.FloodWait ? new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TryAgainLater, error.RetryAt)
                : new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TelegramRefused);
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.SessionUnavailable);
        }
    }

    private async Task<InputPeer?> ResolveOwnMessagePeerAsync(TelegramPeer peer, ImmutableArray<byte> protectedPeers,
        CancellationToken cancellation)
    {
        var input = HistoryInput(peer, protectedPeers);
        for (int page = 0; input is null && page < 8; page++)
        {
            cancellation.ThrowIfCancellationRequested();
            await LearnNextPeerPageAsync();
            input = HistoryInput(peer, protectedPeers);
            if (_peerLookup is null)
                break;
        }
        return input;
    }

    private async Task<bool> IsBasicGroupMemberAsync(long chat, long user, CancellationToken cancellation)
    {
        var full = await ReadPreviewAsync(() => _client.Messages_GetFullChat(chat), cancellation);
        return full.chats.GetValueOrDefault(chat) is Chat group &&
            (group.flags & (Chat.Flags.left | Chat.Flags.deactivated)) == 0 && group.migrated_to is null &&
            full.full_chat is ChatFull { participants: ChatParticipants members } && members.chat_id == chat &&
            members.participants is { } participants && participants.Any(member => member.UserId == user);
    }

    private async Task<OwnMessageSourcePreview> ReadOwnMessageChannelPreview(InputPeerChannel input, TelegramPeer peer, long user,
        OwnMessageWindow window, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
    {
        var channel = new InputChannel(input.channel_id, input.access_hash);
        var details = await ReadCleanupChannelAsync(channel, cancellation);
        if (details is not { } initial)
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);

        bool broadcast = initial.Chat.flags.HasFlag(Channel.Flags.broadcast);
        if (!CanCleanUpChannel(initial.Chat))
            return new OwnMessageSourcePreview.Unavailable(ChannelAccessProblem(initial.Chat));

        bool limitedHistory = initial.Chat.flags.HasFlag(Channel.Flags.forum) || initial.Profile.available_min_id > 0 ||
            initial.Profile.flags.HasFlag(ChannelFull.Flags.hidden_prehistory);
        var result = await ReadOwnMessageChatPreview(input, peer, user, window, limitedHistory, cancellation, report,
            broadcast: broadcast);
        if (result.RetryAt.HasValue)
            return result;
        var current = await ReadCleanupChannelAsync(channel, cancellation);
        return current is { } confirmed && CanCleanUpChannel(confirmed.Chat) &&
            confirmed.Chat.flags.HasFlag(Channel.Flags.broadcast) == broadcast ? result
            : new OwnMessageSourcePreview.Unavailable(current is { } denied
                ? ChannelAccessProblem(denied.Chat) : OwnMessagePreviewProblem.MembershipUnconfirmed);
    }

    private Task<(Channel Chat, ChannelFull Profile)?> ReadCleanupChannelAsync(InputChannel channel, CancellationToken cancellation) =>
        ReadPreviewAsync<(Channel Chat, ChannelFull Profile)?>(async () =>
        {
            try
            {
                var full = await _client.Channels_GetFullChannel(channel);
                return full.chats.GetValueOrDefault(channel.channel_id) is Channel chat &&
                    full.full_chat is ChannelFull profile && profile.id == channel.channel_id ? (chat, profile) : null;
            }
            catch (RpcException error) when (error.Message is "USER_NOT_PARTICIPANT" or "CHAT_ADMIN_REQUIRED" or "CHANNEL_PRIVATE")
            {
                return null;
            }
        }, cancellation);

    private static bool IsCleanupChannelMember(Channel chat) =>
        (chat.flags & (Channel.Flags.left | Channel.Flags.min)) == 0 &&
        (chat.banned_rights?.flags & ChatBannedRights.Flags.view_messages) is null or 0;

    internal static bool CanCleanUpChannel(Channel chat)
    {
        if (!IsCleanupChannelMember(chat))
            return false;
        if (!chat.flags.HasFlag(Channel.Flags.broadcast))
            return chat.flags.HasFlag(Channel.Flags.megagroup);

        var cleanupRights = ChatAdminRights.Flags.post_messages | ChatAdminRights.Flags.delete_messages;
        return chat.flags.HasFlag(Channel.Flags.creator) || (chat.admin_rights?.flags & cleanupRights) is not (null or 0);
    }

    private static OwnMessagePreviewProblem ChannelAccessProblem(Channel chat) =>
        IsCleanupChannelMember(chat) && chat.flags.HasFlag(Channel.Flags.broadcast)
            ? OwnMessagePreviewProblem.ChannelRightsRequired : OwnMessagePreviewProblem.MembershipUnconfirmed;

    private async Task<OwnMessageSourcePreview> ReadOwnMessageChatPreview(InputPeer input, TelegramPeer peer, long user,
        OwnMessageWindow window, bool limitedHistory, CancellationToken cancellation,
        Action<OwnMessageDiscoveryProgress>? report, Func<Task<bool>>? hasAccess = null, bool broadcast = false)
    {
        if (hasAccess is not null && !await hasAccess())
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);

        var cutoff = DateTimeOffset.FromUnixTimeSeconds(window.Before).UtcDateTime;
        // Broadcast posts and direct messages can omit the sender. Their authorship requires the outgoing flag.
        bool searchBySender = !broadcast && input is InputPeerChat or InputPeerChannel;
        var result = await TelegramOwnMessageHistory.ReadAsync(peer, user, window, limitedHistory,
            cursor => ReadPreviewAsync(() => ReadPageAsync(cursor), cancellation), cancellation, report, broadcast);

        return result.RetryAt.HasValue || hasAccess is null || await hasAccess()
            ? result : new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);

        async Task<Messages_MessagesBase> ReadPageAsync(int cursor)
        {
            if (searchBySender)
            {
                try
                {
                    return await _client.Messages_Search(input, "", filter: null, max_date: cutoff,
                        offset_id: cursor, limit: TelegramOwnMessageHistory.PageSize, from_id: new InputPeerSelf());
                }
                catch (RpcException error) when (error.Message is "SEARCH_QUERY_EMPTY" or "FROM_ID_INVALID")
                {
                    searchBySender = false;
                }
            }
            return await _client.Messages_GetHistory(input, offset_id: cursor,
                offset_date: cursor == 0 ? cutoff : default, limit: TelegramOwnMessageHistory.PageSize);
        }
    }

    private async Task<T> ReadPreviewAsync<T>(Func<Task<T>> command, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return await ReadCaptureAsync(command);
    }
}
