using TeleVault.Worker.Storage;
using TeleVault.Contracts;

namespace TeleVault.Data;

internal interface IWorkspaceRow
{
    WorkspaceId WorkspaceId { get; }
}

internal interface IAccountRow : IWorkspaceRow
{
    TelegramAccountId AccountId { get; }
}

internal sealed class ArchiveStore
{
    public int Id { get; init; } = 1;
    public ArchiveIdentity Identity { get; init; } = null!;
    public bool MediaInitialized { get; set; }
    public long LastId { get; set; }
}

internal sealed class Workspace
{
    public WorkspaceId Id { get; init; }
}

internal sealed class ApplicationUser
{
    public ApplicationUserId Id { get; init; }
    public string? LocalReaderName { get; init; }
    public string? PasswordHash { get; set; }
    public string? RecoveryHashes { get; set; }
}

internal sealed class WorkspaceMembership : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId UserId { get; init; }
    public WorkspaceRole Role { get; set; }
    public bool Active { get; set; }
    public long Revision { get; set; }
}

internal sealed class ArchiveMcpSettings : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId OwnerId { get; init; }
    public Guid TokenId { get; set; }
    public string? TokenDigest { get; set; }
    public bool DefaultEnabled { get; set; }
    public long DefaultRevision { get; set; }
}

internal sealed class NamedArchiveSource : IWorkspaceRow
{
    public Guid Id { get; init; }
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId OwnerId { get; init; }
    public string Name { get; set; } = null!;
    public string NormalizedName { get; set; } = null!;
    public long Revision { get; set; }
}

internal sealed class ArchiveSourceChat : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId OwnerId { get; init; }
    public Guid SourceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PeerId { get; init; }
}

internal sealed class TelegramAccountGrant : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ApplicationUserId UserId { get; init; }
}

internal sealed class TelegramChatGrant : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ApplicationUserId UserId { get; init; }
    public PeerId PeerId { get; init; }
}

internal sealed class ReaderChangeSettings : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ApplicationUserId UserId { get; init; }
    public ReaderChangeKind Kind { get; set; }
    public ReaderChangePeriod Period { get; set; } = ReaderChangePeriod.Week;
    public long SeenThrough { get; set; }
}

internal sealed class SecurityAuditEvent : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public SecurityAuditId Id { get; init; }
    public ApplicationUserId? ActorId { get; init; }
    public TelegramAccountId? AccountId { get; init; }
    public Guid? ArchiveConnectionId { get; init; }
    public string Action { get; init; } = "";
    public long Revision { get; init; }
    public long At { get; init; }
}

internal sealed class TelegramRegistration : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public RegistrationRevision Revision { get; set; }
}

internal sealed class ArchiveErasureFile : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public MediaObjectKey StorageKey { get; init; } = null!;
}

internal sealed class TelegramAccount : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public string Name { get; init; } = "";
    public string SortName { get; init; } = "";
    public TelegramUserId? TelegramUserId { get; set; }
    public TelegramUserId? ActiveTelegramUserId { get; set; }
    public TelegramSession Session { get; set; } = null!;
    public AccountControl Control { get; set; } = null!;
    public CapturePolicy Policy { get; set; } = null!;
}

internal sealed class TelegramSession : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public OwnershipGeneration Generation { get; set; }
    public SessionAttemptId? AttemptId { get; set; }
    public RegistrationRevision? Registration { get; set; }
    public long Revision { get; set; }
    public bool WasPaused { get; set; }
    public bool UnconfirmedLogin { get; set; }
    public string Phase { get; set; } = "";
}

internal sealed class AccountControl : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public OwnershipGeneration Generation { get; set; }
    public ControlRevision Revision { get; set; }
    public PolicyRevision PolicyRevision { get; set; }
    public bool SourceEnabled { get; set; }
    public bool Paused { get; set; }
    public bool HasKnownCaptureGap { get; set; }
    public CaptureBatchId? CoverageBatchId { get; set; }
    public CaptureCoverage? BatchCoverage { get; set; }
    // Null means complete or unnecessary. Zero means the initial pass reached the end.
    public long? OriginalConsolidationThrough { get; set; }
}

internal sealed class OwnMessageCleanupRow : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public Guid Id { get; init; }
    public long Chat { get; init; }
    public long Order { get; init; }
    public bool HoldsCapture { get; set; }
    public string State { get; set; } = "";
}

internal sealed class Peer : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId Id { get; init; }
    public PeerSearchDocumentId SearchId { get; init; }
    public TelegramPeerKind Kind { get; init; }
    public SourcePeerId SourceId { get; init; }
    public string Name { get; set; } = "";
    public string SortName { get; set; } = "";
    public bool Selected { get; set; }
    public bool InitialBackfillComplete { get; set; }
    public long? LastRoutineReconciliationBucket { get; set; }
    public bool? TelegramArchived { get; set; }
    public bool? TelegramForum { get; set; }
    public string? TelegramUsername { get; set; }
    public int? TelegramParticipants { get; set; }
    public bool? TelegramBroadcast { get; set; }
}

internal sealed class TelegramPeerAlias : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PeerId { get; init; }
    public string Name { get; init; } = "";
}

internal sealed class TelegramChatFolder : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public int Id { get; init; }
    public string Name { get; set; } = "";
    public string? Emoji { get; set; }
    public int Position { get; set; }
}

internal sealed class TelegramChatFolderMember : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public int FolderId { get; init; }
    public PeerId PeerId { get; init; }
}

internal sealed class ChatMigration : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PredecessorId { get; init; }
    public PeerId? SuccessorId { get; set; }
    public ReaderMigrationState State { get; set; }
    public long ObservedAt { get; init; }
    public byte[] Evidence { get; set; } = [];
    public Peer Predecessor { get; init; } = null!;
    public Peer? Successor { get; set; }
}

internal sealed class SourceCheckpoint : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public CaptureReceipt Receipt { get; set; }
    public byte[] Position { get; set; } = [];
    public byte[] ProtectedPeers { get; set; } = [];
    public CaptureConnection Connection { get; set; }
    public OwnershipGeneration Generation { get; set; }
}

internal enum CaptureConnection { Connecting = 1, Receiving = 2, Interrupted = 3 }

internal sealed class CoverageInterval : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public CoverageId Id { get; init; }
    public CaptureBatchId? BatchId { get; init; }
    public long At { get; init; }
    public CaptureCoverage Reason { get; init; }
}

internal sealed class CapturePolicy : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PolicyRevision Desired { get; set; }
    public PolicyRevision Applied { get; set; }
}

internal sealed class CapturePolicyRevision : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PolicyRevision Revision { get; init; }
    public long At { get; init; }
}

internal sealed class CaptureSelection : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PolicyRevision Revision { get; init; }
    public PeerId PeerId { get; init; }
    public bool Selected { get; init; }
    public PeerId? InheritedFrom { get; init; }
}
