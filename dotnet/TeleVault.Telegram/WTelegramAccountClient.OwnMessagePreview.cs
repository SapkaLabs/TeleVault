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
            InputPeer? input = HistoryInput(peer, protectedPeers);
            for (int i = 0; input is null && i < 8; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                await LearnNextPeerPageAsync();
                input = HistoryInput(peer, protectedPeers);
                if (_peerLookup is null)
                    break;
            }

            return input switch
            {
                InputPeerChat group => await ReadBasicGroupPreview(group, peer, user, window, cancellation, report),
                InputPeerChannel channel => await ReadSupergroupPreview(channel, peer, user, window, cancellation, report),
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

    private async Task<OwnMessageSourcePreview> ReadBasicGroupPreview(InputPeerChat input, TelegramPeer peer, long user,
        OwnMessageWindow window, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
    {
        return await ReadGroupPreview(input, peer, user, window, () => IsBasicGroupMemberAsync(peer.Id, user, cancellation),
            limitedHistory: false, cancellation, report);
    }

    private async Task<bool> IsBasicGroupMemberAsync(long chat, long user, CancellationToken cancellation)
    {
        var full = await ReadPreviewAsync(() => _client.Messages_GetFullChat(chat), cancellation);
        return full.chats.GetValueOrDefault(chat) is Chat group &&
            (group.flags & (Chat.Flags.left | Chat.Flags.deactivated)) == 0 && group.migrated_to is null &&
            full.full_chat is ChatFull { participants: ChatParticipants members } && members.chat_id == chat &&
            members.participants is { } participants && participants.Any(member => member.UserId == user);
    }

    private async Task<OwnMessageSourcePreview> ReadSupergroupPreview(InputPeerChannel input, TelegramPeer peer, long user,
        OwnMessageWindow window, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
    {
        var channel = new InputChannel(input.channel_id, input.access_hash);
        var full = await ReadPreviewAsync(() => _client.Channels_GetFullChannel(channel), cancellation);
        if (full.chats.GetValueOrDefault(peer.Id) is not Channel group ||
            !group.flags.HasFlag(Channel.Flags.megagroup) || group.flags.HasFlag(Channel.Flags.broadcast) ||
            full.full_chat is not ChannelFull profile || profile.id != peer.Id)
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.UnsupportedGroup);
        if (group.flags.HasFlag(Channel.Flags.left))
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);

        async Task<bool> IsMember()
        {
            return await IsSupergroupMemberAsync(channel, user, cancellation);
        }

        bool limitedHistory = group.flags.HasFlag(Channel.Flags.forum) || profile.available_min_id > 0 ||
            profile.flags.HasFlag(ChannelFull.Flags.hidden_prehistory);
        return await ReadGroupPreview(input, peer, user, window, IsMember, limitedHistory, cancellation, report);
    }

    private Task<bool> IsSupergroupMemberAsync(InputChannel channel, long user, CancellationToken cancellation) =>
        ReadPreviewAsync(async () =>
        {
            try
            {
                var result = await _client.Channels_GetParticipant(channel, new InputPeerSelf());
                return result.participant switch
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
            }
            catch (RpcException error) when (error.Message == "USER_NOT_PARTICIPANT")
            {
                return false;
            }
        }, cancellation);

    private async Task<OwnMessageSourcePreview> ReadGroupPreview(InputPeer input, TelegramPeer peer, long user,
        OwnMessageWindow window, Func<Task<bool>> isMember, bool limitedHistory, CancellationToken cancellation,
        Action<OwnMessageDiscoveryProgress>? report)
    {
        if (!await isMember())
            return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);

        var result = await TelegramOwnMessageHistory.ReadAsync(peer, user, window, limitedHistory, before =>
            ReadPreviewAsync(() => _client.Messages_GetHistory(input, offset_id: before,
                offset_date: before == 0 ? DateTimeOffset.FromUnixTimeSeconds(window.Before).UtcDateTime : default,
                limit: TelegramOwnMessageHistory.PageSize), cancellation), cancellation, report);

        return await isMember() ? result : new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);
    }

    private async Task<T> ReadPreviewAsync<T>(Func<Task<T>> command, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return await ReadCaptureAsync(command);
    }
}
