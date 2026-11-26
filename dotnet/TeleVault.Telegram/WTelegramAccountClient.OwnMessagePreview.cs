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
            return new OwnMessageSourcePreview.Unavailable(error.FloodWait
                ? OwnMessagePreviewProblem.TryAgainLater : OwnMessagePreviewProblem.TelegramRefused);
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
        var full = await ReadPreviewAsync(() => _client.Channels_GetFullChannel(channel), cancellation);
        if (full.chats.GetValueOrDefault(peer.Id) is not Channel group ||
            full.full_chat is not ChannelFull profile || profile.id != peer.Id)
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.UnsupportedGroup);

        bool broadcast = group.flags.HasFlag(Channel.Flags.broadcast);
        bool limitedHistory = group.flags.HasFlag(Channel.Flags.forum) || profile.available_min_id > 0 ||
            profile.flags.HasFlag(ChannelFull.Flags.hidden_prehistory);

        async Task<bool> HasAccess()
        {
            var current = await ReadCleanupChannelAccessAsync(channel, user, cancellation);
            return current is not null && current.flags.HasFlag(Channel.Flags.broadcast) == broadcast;
        }

        return await ReadOwnMessageChatPreview(input, peer, user, window, limitedHistory, cancellation, report, HasAccess, broadcast);
    }

    private Task<Channel?> ReadCleanupChannelAccessAsync(InputChannel channel, long user, CancellationToken cancellation) =>
        ReadPreviewAsync<Channel?>(async () =>
        {
            try
            {
                var result = await _client.Channels_GetParticipant(channel, new InputPeerSelf());
                return result.chats.GetValueOrDefault(channel.channel_id) is Channel chat &&
                    CanCleanUpChannel(chat, result.participant, user) ? chat : null;
            }
            catch (RpcException error) when (error.Message is "USER_NOT_PARTICIPANT" or "CHAT_ADMIN_REQUIRED" or "CHANNEL_PRIVATE")
            {
                return null;
            }
        }, cancellation);

    internal static bool CanCleanUpChannel(Channel chat, ChannelParticipantBase participant, long user)
    {
        bool isMember = participant switch
        {
            ChannelParticipantSelf item => item.user_id == user,
            ChannelParticipantCreator item => item.user_id == user,
            ChannelParticipantAdmin item => item.user_id == user,
            ChannelParticipant item => item.user_id == user,
            ChannelParticipantBanned { peer: PeerUser member, banned_rights: { } rights } item =>
                member.user_id == user && !item.flags.HasFlag(ChannelParticipantBanned.Flags.left) &&
                !rights.flags.HasFlag(ChatBannedRights.Flags.view_messages),
            _ => false,
        };
        if (!isMember || chat.flags.HasFlag(Channel.Flags.left))
            return false;
        if (!chat.flags.HasFlag(Channel.Flags.broadcast))
            return chat.flags.HasFlag(Channel.Flags.megagroup);

        var cleanupRights = ChatAdminRights.Flags.post_messages | ChatAdminRights.Flags.delete_messages;
        var adminRights = participant is ChannelParticipantAdmin admin ? admin.admin_rights : chat.admin_rights;
        return participant is ChannelParticipantCreator || (adminRights?.flags & cleanupRights) is not (null or 0);
    }

    private async Task<OwnMessageSourcePreview> ReadOwnMessageChatPreview(InputPeer input, TelegramPeer peer, long user,
        OwnMessageWindow window, bool limitedHistory, CancellationToken cancellation,
        Action<OwnMessageDiscoveryProgress>? report, Func<Task<bool>>? hasAccess = null, bool broadcast = false)
    {
        var denied = broadcast ? OwnMessagePreviewProblem.ChannelRightsRequired : OwnMessagePreviewProblem.MembershipUnconfirmed;
        if (hasAccess is not null && !await hasAccess())
            return new OwnMessageSourcePreview.Unavailable(denied);

        var result = await TelegramOwnMessageHistory.ReadAsync(peer, user, window, limitedHistory, before =>
            ReadPreviewAsync(() => _client.Messages_GetHistory(input, offset_id: before,
                offset_date: before == 0 ? DateTimeOffset.FromUnixTimeSeconds(window.Before).UtcDateTime : default,
                limit: TelegramOwnMessageHistory.PageSize), cancellation), cancellation, report, broadcast);

        return hasAccess is null || await hasAccess() ? result : new OwnMessageSourcePreview.Unavailable(denied);
    }

    private async Task<T> ReadPreviewAsync<T>(Func<Task<T>> command, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return await ReadCaptureAsync(command);
    }
}
