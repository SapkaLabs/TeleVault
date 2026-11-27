using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    private async Task<(CapturedPeerProfile?, GroupRosterObservation)> ReadBasicGroupAsync(TelegramPeer peer, InputPeerChat input)
    {
        try
        {
            var result = await ReadCaptureAsync(() => _client.Messages_GetFullChat(input.chat_id));
            if (result.full_chat is not ChatFull full || full.id != peer.Id)
                return (null, new(peer, GroupRosterCoverage.Unavailable, []));
            var roster = BasicGroupRoster(peer, full.participants, result.users);
            int? count = full.participants is ChatParticipants participants ? participants.participants?.Length : null;
            return (new(ClipBio(full.about), count), roster);
        }
        catch (TelegramCaptureUnavailableException error) when (!error.FloodWait)
        {
            return (null, new(peer, GroupRosterCoverage.Unavailable, []));
        }
    }

    internal static GroupRosterObservation BasicGroupRoster(TelegramPeer peer, ChatParticipantsBase? participants,
        Dictionary<long, User>? users)
    {
        if (participants is not ChatParticipants { participants: { } rows } complete || complete.chat_id != peer.Id)
            return new(peer, participants is ChatParticipantsForbidden ? GroupRosterCoverage.Hidden : GroupRosterCoverage.Unavailable, []);
        var members = rows.Where(row => row.UserId > 0).DistinctBy(row => row.UserId)
            .Take(GroupRosterObservation.MemberLimit)
            .Select(row => RosterMember(row.UserId, users, row is ChatParticipant member ? member.date : default)).ToImmutableArray();
        var coverage = members.Length == rows.Length && complete.version > 0
            ? GroupRosterCoverage.Complete : GroupRosterCoverage.Partial;
        return new(peer, coverage, members, complete.version > 0 ? complete.version : null);
    }

    private async Task<GroupRosterObservation> ReadSupergroupRosterAsync(TelegramPeer peer, InputPeerChannel input)
    {
        var channel = new InputChannel(input.channel_id, input.access_hash);
        var visible = new Dictionary<long, GroupRosterMember>();
        GroupRosterCoverage coverage = GroupRosterCoverage.Partial;
        try
        {
            var result = await ReadCaptureAsync(() => _client.Channels_GetFullChannel(channel));
            if (result.full_chat is not ChannelFull full || full.id != peer.Id)
                return new(peer, GroupRosterCoverage.Unavailable, []);
            bool hidden = full.flags2.HasFlag(ChannelFull.Flags2.participants_hidden);
            if (!full.flags.HasFlag(ChannelFull.Flags.can_view_participants))
                return new(peer, hidden ? GroupRosterCoverage.Hidden : GroupRosterCoverage.Unavailable, []);
            if (hidden)
                coverage = GroupRosterCoverage.Hidden;
            const int pageSize = 200;
            for (int offset = 0; offset < GroupRosterObservation.MemberLimit; offset += pageSize)
            {
                var read = await ReadCaptureAsync(() => _client.Channels_GetParticipants(channel,
                    new ChannelParticipantsRecent(), offset, pageSize, hash: 0));
                if (read is not Channels_ChannelParticipants { participants: { } participants } page)
                    break;
                foreach (var member in VisibleSupergroupMembers(participants.Take(pageSize), page.users))
                    visible.TryAdd(member.User, member);
                if (participants.Length < pageSize || page.count <= offset + participants.Length)
                    break;
            }
        }
        catch (TelegramCaptureUnavailableException error) when (!error.FloodWait)
        {
            if (visible.Count == 0 && coverage != GroupRosterCoverage.Hidden)
                coverage = GroupRosterCoverage.Unavailable;
        }
        return new(peer, coverage, [.. visible.Values]);
    }

    internal static IEnumerable<GroupRosterMember> VisibleSupergroupMembers(IEnumerable<ChannelParticipantBase> participants,
        Dictionary<long, User>? users) =>
        participants.Take(GroupRosterObservation.MemberLimit).Select(row => row switch
        {
            ChannelParticipant member => (User: member.user_id, Date: member.date),
            ChannelParticipantSelf self => (User: self.user_id, Date: self.date),
            ChannelParticipantCreator creator => (User: creator.user_id, Date: default(DateTime)),
            ChannelParticipantAdmin admin => (User: admin.user_id, Date: admin.date),
            ChannelParticipantBanned { peer: PeerUser peer } restricted when TelegramObservationMapper.IsChannelMember(restricted)
                => (User: peer.user_id, Date: default(DateTime)),
            _ => (User: 0L, Date: default(DateTime)),
        }).Where(member => member.User > 0).DistinctBy(member => member.User)
            .Select(member => RosterMember(member.User, users, member.Date));

    private static GroupRosterMember RosterMember(long user, Dictionary<long, User>? users, DateTime date) =>
        new(user, users?.GetValueOrDefault(user) is { } profile && profile.id == user
            ? TelegramObservationMapper.GroupProfile(profile) : null,
            date >= DateTime.UnixEpoch ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)).ToUnixTimeSeconds() : null);
}
