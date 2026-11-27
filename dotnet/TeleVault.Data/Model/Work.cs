using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class ArchiveJob : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ArchiveJobId Id { get; init; }
    public ArchiveJobKind Kind { get; init; }
    public string Target { get; init; } = "";
    public PeerId PeerId { get; init; }
    public MediaRevisionId? MediaId { get; init; }
    public ArchiveJobStatus Status { get; set; } = ArchiveJobStatus.Ready;
    public ArchiveJobCondition? Condition { get; set; }
    public long Progress { get; set; }
    public long? LastSuccessAt { get; set; }
    public int Failures { get; set; }
    public long EligibleAt { get; set; }
    public int Episode { get; set; } = 1;
    public JobAttemptId? AttemptId { get; set; }
    public TelegramAccount Account { get; init; } = null!;
    public Peer Peer { get; init; } = null!;
    public MediaRevision? Media { get; init; }
    public BackfillCursor? Cursor { get; set; }
    public int? HistoryPageLimit { get; set; }
}

internal sealed class BackfillCursor : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ArchiveJobId JobId { get; init; }
    public int NextBefore { get; set; }
    public int UpperBound { get; set; }
}

internal sealed class DetailRecoveryRun : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ArchiveJobId JobId { get; init; }
    public int? NextBefore { get; init; }
    public ArchiveJob Job { get; init; } = null!;
}

internal sealed class DetailRecoveryTarget : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ArchiveJobId JobId { get; init; }
    public ObservationId ObservationId { get; init; }
    public MessageObservationRow Observation { get; init; } = null!;
    public DetailRecoveryOutcome? Outcome { get; set; }
    public string? Detail { get; set; }
    public long? CheckedAt { get; set; }
}

internal enum AttemptOutcome { Complete = 1, Progress, Failed, Waiting, Unavailable, Damaged, Interrupted, Cancelled }

internal sealed class JobAttempt : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ArchiveJobId JobId { get; init; }
    public JobAttemptId Id { get; init; }
    public JobOwnerId Owner { get; init; }
    public OwnershipGeneration Generation { get; init; }
    public PolicyRevision PolicyRevision { get; init; }
    public ControlRevision ControlRevision { get; init; }
    public int Episode { get; init; }
    public long ExpiresAt { get; set; }
    public AttemptOutcome? Result { get; set; }
}

internal sealed class BrowserStream : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public BrowserStreamEpoch Epoch { get; set; }
    public BrowserSequence Floor { get; set; }
    public BrowserSequence HighWater { get; set; }
}

internal sealed class BrowserNotification : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public BrowserSequence Id { get; init; }
    public TelegramAccountId? AccountId { get; init; }
    public ArchiveResource Resource { get; init; }
    public long CommittedAt { get; init; }
    public bool AffectsAllChats { get; init; }
}

internal sealed class BrowserNotificationChat : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public BrowserSequence NotificationId { get; init; }
    public PeerId PeerId { get; init; }
}

internal sealed class ReaderSettings : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId UserId { get; init; }
    public TelegramAccountId? AccountId { get; set; }
    public PeerId? PeerId { get; set; }
    public ReaderTheme Theme { get; set; } = ReaderTheme.System;
    public long Revision { get; set; }
}

internal sealed class ReaderPersonalSettings : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId UserId { get; init; }
    public ReaderWallpaperKind Wallpaper { get; set; }
    public string? WallpaperMime { get; set; }
    public byte[]? WallpaperImage { get; set; }
    public bool Notifications { get; set; }
    public bool StatisticsMenuHidden { get; set; }
    public int StatisticsRefreshMinutes { get; set; }
}
