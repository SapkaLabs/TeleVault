using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal readonly record struct TelegramCommonPosition(int Pts, int Qts, int Seq, DateTime Date);

internal sealed record TelegramDifferencePage<T>(T? Eligible, ImmutableArray<CaptureInput> Inputs, bool More,
    CaptureCoverage? Coverage = null, int? RecoveryFloor = null) where T : struct;

/// <summary>A reply proposes a checkpoint. A caller still has to commit every input to advance it.</summary>
internal sealed class TelegramDifference(TelegramObservationMapper observations)
{
    internal TelegramDifferencePage<TelegramCommonPosition> Common(Updates_DifferenceBase response, TelegramCommonPosition before)
    {
        if (response is Updates_DifferenceEmpty empty)
        {
            if (empty.date < before.Date || empty.seq < before.Seq)
                return new(null, [], false, CaptureCoverage.Unverified);
            return new(before with { Date = empty.date, Seq = empty.seq }, [], false);
        }

        if (response is Updates_DifferenceTooLong { pts: > 0 } tooLong && tooLong.pts >= before.Pts)
            return new(null, [], false, CaptureCoverage.Interrupted, RecoveryFloor: tooLong.pts);
        if (response is not (Updates_Difference or Updates_DifferenceSlice) || response.State is not { } state)
            return new(null, [], false, CaptureCoverage.Unverified);

        string? Display(Peer peer) => DisplayName(response.UserOrChat(peer));
        var input = Map(response.NewMessages, response.OtherUpdates, Display, id => response.UserOrChat(new PeerUser { user_id = id }) as User);
        bool hasCommonEvidence = !input.IsEmpty;
        int encrypted = response.NewEncryptedMessages?.Length ?? 0;
        if (encrypted != 0)
            input = [.. input, .. Enumerable.Repeat<CaptureInput>(new OutsideMessageArchive(), encrypted)];

        var proposed = new TelegramCommonPosition(state.pts, state.qts, state.seq, state.date);
        bool coverageGap = proposed.Pts > before.Pts && !hasCommonEvidence || proposed.Qts > before.Qts && encrypted == 0;
        if (coverageGap || proposed.Pts < before.Pts || proposed.Qts < before.Qts || proposed.Seq < before.Seq || proposed.Date < before.Date)
            return new(null, input, false, CaptureCoverage.Unverified);
        return new(proposed, input, response is Updates_DifferenceSlice);
    }

    internal TelegramDifferencePage<int> Channel(Updates_ChannelDifferenceBase response, TelegramPeer channel, int before)
    {
        if (channel.Kind != TelegramPeerKind.Channel)
            throw new ArgumentException("A channel difference requires a channel peer.", nameof(channel));

        switch (response)
        {
            case Updates_ChannelDifferenceTooLong snapshot:
                int? recovered = snapshot.dialog is Dialog { pts: > 0 } dialog &&
                    TelegramObservationMapper.ReadPeer(dialog.Peer) == channel && dialog.pts >= before ? dialog.pts : null;
                return new(null, Map(snapshot.messages, null, peer => ReadChannelDisplay(peer, snapshot.users, snapshot.chats),
                        id => snapshot.users?.GetValueOrDefault(id), channel),
                    false, recovered.HasValue ? CaptureCoverage.Interrupted : CaptureCoverage.Unverified, RecoveryFloor: recovered);
            case Updates_ChannelDifference page:
                var inputs = Map(page.NewMessages, page.OtherUpdates, peer => ReadChannelDisplay(peer, page.users, page.chats),
                    id => page.users?.GetValueOrDefault(id), channel);
                if (page.Pts < before || page.Pts > before && inputs.IsEmpty)
                    return new(null, inputs, false, CaptureCoverage.Unverified);
                return new(page.Pts, inputs, !page.Final);
            case Updates_ChannelDifferenceEmpty empty when empty.Pts == before:
                return new(before, [], false);
            default:
                return new(null, [], false, CaptureCoverage.Unverified);
        }
    }

    private ImmutableArray<CaptureInput> Map(IEnumerable<MessageBase>? messages, IEnumerable<Update>? updates,
        Func<Peer, string?> display, Func<long, User?> users, TelegramPeer? channel = null)
    {
        var inputs = ImmutableArray.CreateBuilder<CaptureInput>();
        foreach (var message in messages ?? [])
            inputs.Add(observations.MapMessage(message, position: null, display, channel, users));
        foreach (var update in updates ?? [])
            inputs.AddRange(observations.MapUpdate(update, display, users));
        return inputs.ToImmutable();
    }

    private static string? ReadChannelDisplay(Peer peer, Dictionary<long, User>? users, Dictionary<long, ChatBase>? chats) =>
        peer is PeerUser ? DisplayName(users?.GetValueOrDefault(peer.ID)) : DisplayName(chats?.GetValueOrDefault(peer.ID));

    private static string? DisplayName(IPeerInfo? value) => value switch
    {
        User user => $"{user.first_name} {user.last_name}".Trim(),
        ChatBase chat => chat.Title,
        _ => null,
    };
}
