using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

internal enum DetailRecoveryOutcome { Recovered, NoAdditionalDetails, Unavailable, SourceChanged, EditUnverified }
internal sealed record DetailRecoverySelection(int? Before = null);
internal sealed record DetailRecoveryItem(long Message, DetailRecoveryOutcome Outcome);
internal sealed record DetailRecoveryReport(long Job, ArchiveJobStatus Status, int Requested, int? NextBefore,
    IReadOnlyList<DetailRecoveryItem> Items);
internal sealed record DetailRecoveryStatus(bool CanRun, DetailRecoveryReport? Report);
internal sealed record DetailRecoveryRequest(TelegramPeer Peer, ImmutableArray<int> Messages)
{
    internal const int BatchSize = 64;
}
internal sealed record DetailRecoveryClaim(LiveCaptureAuthority Authority, long Job, long Attempt, DetailRecoveryRequest Request);
