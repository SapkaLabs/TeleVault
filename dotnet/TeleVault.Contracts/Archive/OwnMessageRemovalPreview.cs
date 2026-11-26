using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

/// <summary>UTC sending-time scope for a read-only Telegram removal preview.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OwnMessagePreviewSelection.All), "all")]
[JsonDerivedType(typeof(OwnMessagePreviewSelection.Range), "range")]
[JsonDerivedType(typeof(OwnMessagePreviewSelection.ThroughNow), "now")]
internal abstract record OwnMessagePreviewSelection
{
    internal sealed record All : OwnMessagePreviewSelection;
    internal sealed record Range(string From, string To) : OwnMessagePreviewSelection;
    internal sealed record ThroughNow(string From) : OwnMessagePreviewSelection;
}

internal enum OwnMessagePreviewMode { All, Range, Now }
internal sealed record OwnMessageWindow(OwnMessagePreviewMode Mode, long? From, long Before, long? RequestedTo)
{
    internal static OwnMessageWindow Resolve(OwnMessagePreviewSelection selection, TimeProvider clock)
    {
        long cutoff = clock.GetUtcNow().ToUnixTimeSeconds();
        return selection switch
        {
            OwnMessagePreviewSelection.All => new(OwnMessagePreviewMode.All, null, cutoff, null),
            OwnMessagePreviewSelection.Range range => Within(OwnMessagePreviewMode.Range, ReadUtc(range.From), ReadUtc(range.To), cutoff),
            OwnMessagePreviewSelection.ThroughNow now => Within(OwnMessagePreviewMode.Now, ReadUtc(now.From), null, cutoff),
            _ => throw new ArgumentException("Choose a valid preview time scope."),
        };
    }

    private static OwnMessageWindow Within(OwnMessagePreviewMode mode, long from, long? to, long cutoff)
    {
        long before = Math.Min(to ?? cutoff, cutoff);
        return from < before ? new(mode, from, before, to)
            : throw new ArgumentException("From must be earlier than the preview cutoff and To.");
    }

    private static long ReadUtc(string value) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? instant.ToUnixTimeSeconds() : throw new ArgumentException("Enter a date and time in UTC.");
}

internal sealed record OwnMessagePreviewTarget(long Chat, string Name, TelegramPeer Peer);
internal sealed record OwnMessageCandidate(int Id, long SentAt, byte[] Fingerprint,
    IReadOnlyList<int> OriginalPositions);
internal sealed record OwnMessageBackup(byte[] Fingerprint, IReadOnlyList<OwnMessageOriginal> Originals);
internal sealed record OwnMessageOriginal(int Position, MediaObjectKey Key, long Length);

internal enum OwnMessageCoverage { AccessibleHistory, LimitedHistory, Interrupted, ScanLimit }
internal enum OwnMessagePreviewProblem { SessionUnavailable, MembershipUnconfirmed, UnsupportedGroup, TelegramRefused, TryAgainLater, ChannelRightsRequired }
internal enum OwnMessageBackupStatus { BackedUp, Missing, Incomplete }

internal abstract record OwnMessageSourcePreview(DateTimeOffset? RetryAt)
{
    internal sealed record Read(IReadOnlyList<OwnMessageCandidate> Candidates, OwnMessageCoverage Coverage,
        OwnMessagePreviewProblem? Problem = null, DateTimeOffset? RetryAt = null) : OwnMessageSourcePreview(RetryAt);
    internal sealed record Unavailable(OwnMessagePreviewProblem Problem, DateTimeOffset? RetryAt = null) : OwnMessageSourcePreview(RetryAt);
}

/// <summary>Telegram matches for the selected scope and their coverage in this account archive.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OwnMessagePreviewResponse.Read), "results")]
[JsonDerivedType(typeof(OwnMessagePreviewResponse.Unavailable), "unavailable")]
internal abstract record OwnMessagePreviewResponse
{
    internal sealed record Read(ReaderAccount Account, OwnMessagePreviewGroup Group, OwnMessageWindow Window,
        OwnMessageCoverage Coverage, OwnMessagePreviewProblem? Problem, int Count,
        OwnMessageBackupCounts? Backups,
        Guid? Cleanup = null, DateTimeOffset? RetryAt = null) : OwnMessagePreviewResponse;
    internal sealed record Unavailable(OwnMessagePreviewProblem Problem, DateTimeOffset? RetryAt = null) : OwnMessagePreviewResponse;
}

internal sealed record OwnMessagePreviewGroup(long Id, string Name);
internal sealed record OwnMessageBackupCounts(int Missing, int Incomplete);
internal sealed record OwnMessageDiscoveryProgress(int Checked, int Matches, DateTimeOffset? RetryAt = null);

internal interface IOwnMessagePreviewSource
{
    Task<OwnMessageSourcePreview> PreviewOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
        ImmutableArray<byte> protectedPeers, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report);
}
