namespace TeleVault.Worker.Storage;

internal enum ArchiveJobKind { Projection = 1, Reconciliation = 2, Media = 3, Backfill = 4, RecoverDetails = 5 }

internal enum ArchiveJobStatus
{
    Ready = 1, Running = 2, RetryScheduled = 3, Waiting = 4, NeedsAttention = 5,
    SourceUnavailable = 6, Complete = 7, Cancelled = 8, Paused = 9,
}

internal enum ArchiveJobCondition
{
    Offline = 1, Telegram = 2, StoragePressure = 3, StorageMissing = 4,
    Authorization = 5, HistoricalBytes = 6, IntegrityRepair = 7, OriginalMissing = 8, SourceSizeLimit = 9,
    WaitingForChatAccess = 10, SourceRevisionUnavailable = 11, AutomaticRetriesStopped = 12,
    LegacyMediaReasonUnknown = 13, AmbiguousMediaFailure = 14, ChatAccessUnconfirmed = 15, StagedOriginalDamaged = 16,
}

/// <summary>An available original and its approved preview type, when one exists.</summary>
internal sealed record WorkOriginal(long Id, string? Mime, string? Name);

internal readonly record struct ArchiveWorkQuery(long? Account, long After, bool IncludeFinished = true, bool DownloadedOnly = false);

/// <summary>A bounded, account-scoped job listing with durable progress and retry state.</summary>
internal sealed record ArchiveJobView(long Id, long Account, string AccountName, ArchiveJobKind Kind, ArchiveJobStatus Status,
    ArchiveJobCondition? Condition, long Progress, int Failures, long EligibleAt, WorkOriginal? Original, long? Total, long? LastSuccessAt);
internal sealed record ArchiveWorkSnapshot(IReadOnlyList<ArchiveJobView> Jobs, ArchiveCursor Cursor);

internal enum RetryArchiveJob { Accepted, Missing, Blocked }
