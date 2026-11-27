using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

internal enum OwnMessageCleanupPhase { Discovering, AwaitingConfirmation, Removing, Completed, Stopped, Canceled }
internal enum OwnMessageCleanupIssue { Interrupted, AccessChanged, TelegramRefused, Unverified, RateLimited }
internal enum OwnMessagePresence { Absent, Eligible, OtherMessage, Unknown }

internal sealed record OwnMessageCleanup(Guid Id, long Chat, long Actor, long Generation, long User, OwnMessageWindow Window,
    DateTimeOffset Expires, OwnMessageCleanupPhase Phase, long Version, IReadOnlyList<int> Pending, IReadOnlyList<int> Submitted,
    int Total = 0, int Removed = 0, int AlreadyAbsent = 0, int Skipped = 0, bool AcknowledgeMissing = false,
    bool CancelRequested = false, OwnMessageCleanupIssue? Issue = null, DateTimeOffset? RetryAfter = null)
{
    internal bool HoldsCapture => Phase is OwnMessageCleanupPhase.Discovering or OwnMessageCleanupPhase.AwaitingConfirmation
        or OwnMessageCleanupPhase.Removing;

    internal OwnMessageCleanupStatus Status() => new(Id, Phase, Total, Removed, AlreadyAbsent, Skipped,
        Total - Removed - AlreadyAbsent - Skipped - (Phase == OwnMessageCleanupPhase.Removing ? 0 : Submitted.Count),
        Phase == OwnMessageCleanupPhase.Removing ? 0 : Submitted.Count, Issue, RetryAfter, CancelRequested);
}

internal sealed record OwnMessageCleanupStatus(Guid Id, OwnMessageCleanupPhase Phase, int Total, int Removed, int AlreadyAbsent,
    int Skipped, int Remaining, int Unverified, OwnMessageCleanupIssue? Issue, DateTimeOffset? RetryAfter, bool CancelRequested);

internal sealed record ConfirmOwnMessageCleanup(bool AcknowledgeMissingBackups);

internal sealed record OwnMessageBatchRead(bool AccessConfirmed, IReadOnlyDictionary<int, OwnMessagePresence> Messages);
internal sealed record OwnMessageBatchSend(OwnMessageCleanupIssue? Issue = null, DateTimeOffset? RetryAfter = null);

internal interface IOwnMessageCleanupSource
{
    Task<OwnMessageBatchRead> InspectOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
        IReadOnlyList<int> ids, ImmutableArray<byte> protectedPeers, CancellationToken cancellation);

    Task<OwnMessageBatchSend> RemoveOwnMessagesAsync(TelegramPeer peer, IReadOnlyList<int> ids,
        ImmutableArray<byte> protectedPeers, CancellationToken cancellation);
}
