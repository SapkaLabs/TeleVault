using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal static class TelegramOwnMessageHistory
{
    internal const int PageSize = 100;
    private const int CandidateLimit = 10_000;
    private static readonly TimeSpan AutomaticFloodWait = TimeSpan.FromSeconds(60);
    private static readonly TelegramObservationMapper Observations = new((_, _) => []);

    internal static async Task<OwnMessageSourcePreview> ReadAsync(TelegramPeer peer, long user, OwnMessageWindow window,
        bool limitedHistory, Func<int, Task<Messages_MessagesBase>> getPage, CancellationToken cancellation,
        Action<OwnMessageDiscoveryProgress>? report = null, bool broadcast = false, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        List<OwnMessageCandidate> candidates = [];
        var coverage = limitedHistory ? OwnMessageCoverage.LimitedHistory : OwnMessageCoverage.AccessibleHistory;
        DateTime? start = window.From is { } from ? DateTimeOffset.FromUnixTimeSeconds(from).UtcDateTime : null;
        var lastDate = DateTime.MaxValue;
        int cursor = 0;
        int examined = 0;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            Messages_MessagesBase response;
            try { response = await getPage(cursor); }
            catch (TelegramCaptureUnavailableException error)
            {
                if (error.FloodWait)
                {
                    var wait = error.RetryAt - clock.GetUtcNow();
                    if (wait <= AutomaticFloodWait)
                    {
                        report?.Invoke(new(examined, candidates.Count, error.RetryAt));
                        if (wait > TimeSpan.Zero)
                            await Task.Delay(wait, clock, cancellation);
                        continue;
                    }
                }

                var problem = error.FloodWait ? OwnMessagePreviewProblem.TryAgainLater : OwnMessagePreviewProblem.TelegramRefused;
                DateTimeOffset? retryAt = error.FloodWait ? error.RetryAt : null;
                return cursor == 0 ? new OwnMessageSourcePreview.Unavailable(problem, retryAt)
                    : new OwnMessageSourcePreview.Read(candidates, OwnMessageCoverage.Interrupted, problem, retryAt);
            }

            if (response is not (Messages_Messages or Messages_MessagesSlice or Messages_ChannelMessages) ||
                response.Messages is not { Length: <= PageSize } messages)
                return new OwnMessageSourcePreview.Read(candidates, OwnMessageCoverage.Interrupted);

            if (messages.Length == 0)
                return new OwnMessageSourcePreview.Read(candidates, coverage);

            int? next = null;
            var repeated = messages.GroupBy(message => message.ID).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            foreach (var message in messages)
            {
                if (message.ID <= 0 || cursor != 0 && message.ID >= cursor || repeated.Contains(message.ID) ||
                    TelegramObservationMapper.ReadPeer(message.Peer) != peer || message is MessageEmpty)
                {
                    coverage = OwnMessageCoverage.Interrupted;
                    continue;
                }
                examined++;
                next = next is { } saved ? Math.Min(saved, message.ID) : message.ID;
                if (message.Date <= DateTime.UnixEpoch)
                {
                    coverage = OwnMessageCoverage.Interrupted;
                    continue;
                }
                if (message.Date > lastDate)
                    coverage = OwnMessageCoverage.Interrupted;
                lastDate = message.Date;
                if (message is not Message regular)
                    continue;
                if (!IsOwnMessage(regular, peer, user, broadcast))
                    continue;
                if (Observations.MapMessage(regular, null, _ => null, peer) is not MessageObservation
                    { State: PresentMessage { SentAt: { } sent } present } observation || sent < window.From || sent >= window.Before)
                    continue;
                if (candidates.Count == CandidateLimit)
                    return new OwnMessageSourcePreview.Read(candidates, OwnMessageCoverage.ScanLimit);

                var originals = present.Media.Select((media, index) => (media, index))
                    .Where(item => item.media.Kind is CapturedMediaKind.Photo or CapturedMediaKind.Document ||
                        item.media.SourceId.HasValue && item.media.Length.HasValue)
                    .Select(item => item.index).ToArray();
                candidates.Add(new(message.ID, sent, observation.SourceIdentity.ToArray(), originals));
            }
            report?.Invoke(new(examined, candidates.Count));
            if (next is not { } boundary)
                return new OwnMessageSourcePreview.Read(candidates, OwnMessageCoverage.Interrupted);
            // History is newest first. Read past From so replies split within that second are included.
            if (start is { } inclusiveStart && lastDate < inclusiveStart && coverage != OwnMessageCoverage.Interrupted)
                return new OwnMessageSourcePreview.Read(candidates, coverage);
            cursor = boundary;
        }
    }

    internal static bool IsOwnMessage(Message message, TelegramPeer peer, long user, bool broadcast)
    {
        if (message.fwd_from is not null || message.via_bot_id != 0 || message.via_business_bot_id != 0)
            return false;
        if (broadcast && (message.id == 1 || !message.flags.HasFlag(Message.Flags.post)))
            return false;
        if (message.from_id is PeerUser sender)
            return sender.user_id == user;

        bool outgoing = message.flags.HasFlag(Message.Flags.out_);
        if (peer.Kind == TelegramPeerKind.User)
            return message.from_id is null && (outgoing || peer.Id == user);
        // A broadcast can omit the author or use its own identity. Telegram's outgoing flag identifies the sender's copy.
        return broadcast && outgoing && (message.from_id is null ||
            message.from_id is PeerChannel channel && channel.channel_id == peer.Id);
    }
}
