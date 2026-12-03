namespace TeleVault.Worker.Storage;

internal sealed record OriginalDuplicateGroup(long Length, long Paths);

internal sealed record OriginalConsolidationCandidate(long Blob, MediaManifest? Manifest);

internal sealed record OriginalConsolidationUpgrade(AccountArchive Scope, long Through);

internal sealed record UpgradeOriginalCandidate(MediaManifest? Manifest, bool Active);

internal sealed record OriginalConsolidationExclusions(long UnverifiedOrDamaged, long Active);

internal enum OriginalConsolidationState { Indexed, Repointed, SourceGone, SourceChanged, SurvivorChanged }

internal readonly record struct OriginalConsolidationCommit(OriginalConsolidationState State, int Attachments);
internal sealed record OriginalConsolidationAudit(AccountArchive Scope, long Actor, long Revision);
internal enum OriginalConsolidationOutcome { Completed, CleanupDeferred, Interrupted }

internal interface IOriginalDigestTally : IDisposable
{
    bool Add(ReadOnlySpan<byte> sha256);
    void Clear();
}

/// <summary>Account-scoped original inventory and consolidation totals with no private archive identifiers.</summary>
internal sealed record OriginalConsolidationReport(long CandidateGroups, long DuplicatePaths, long CandidateBytes,
    long VerifiedObjects, long VerifiedDuplicatePaths, long VerifiedDuplicateBytes,
    long UnverifiedOrDamagedObjects, long ActiveExclusions, long SkippedObjects,
    long RepointedAttachments, long DeferredCleanup, long ReclaimedPaths, long ReclaimedBytes);
