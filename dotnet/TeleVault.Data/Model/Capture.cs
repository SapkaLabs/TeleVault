using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class Message : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public MessageId Id { get; init; }
    public PeerId PeerId { get; init; }
    public SourceMessageId SourceId { get; init; }
    public Guid? ReaderLink { get; set; }
    public CurrentConversation? Current { get; set; }
}

internal sealed class CaptureBatch : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public CaptureBatchId Id { get; init; }
    public CaptureDeliveryId Delivery { get; init; }
    public CaptureReceipt? Receipt { get; init; }
    public OwnershipGeneration Generation { get; init; }
    public PolicyRevision PolicyRevision { get; init; }
    public ControlRevision ControlRevision { get; init; }
    public ReaderProvenance Origin { get; init; }
    public long ObservedAt { get; init; }
}

internal enum InputOutcome { Captured = 1, OutsidePolicy, OutsideMessageArchive, Unresolved, Repeated }

internal sealed class CaptureInputRow : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public CaptureBatchId BatchId { get; init; }
    public int Ordinal { get; init; }
    public InputOutcome Outcome { get; init; }
    public TelegramPeerKind? PeerKind { get; init; }
    public SourcePeerId? SourcePeerId { get; init; }
    public SourceMessageId? SourceMessageId { get; init; }
    public ObservationId? RepeatedObservationId { get; init; }
    public byte[]? ProtectedEvidence { get; init; }
}

internal enum ObservationDisposition { Current = 1, Historical, Corroborates, Unresolved }

internal sealed class MessageObservationRow : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ObservationId Id { get; init; }
    public MessageId MessageId { get; init; }
    public CaptureBatchId BatchId { get; init; }
    public int Ordinal { get; init; }
    public ObservationDisposition Disposition { get; init; }
    public int? StreamKind { get; init; }
    public SourceStreamId? StreamId { get; init; }
    public int? Pts { get; init; }
    public byte[] SourceIdentity { get; init; } = [];
    public bool Deleted { get; init; }
    public string? Body { get; init; }
    public string? TextEntities { get; init; }
    public string? Detail { get; init; }
    public long? PollId { get; init; }
    public long? Album { get; init; }
    public bool Forwarded { get; init; }
    public TelegramPeerKind? ForwardKind { get; init; }
    public SourcePeerId? ForwardPeer { get; init; }
    public SourceMessageId? ForwardPost { get; init; }
    public long? SentAt { get; init; }
    public long? EditedAt { get; init; }
    public TelegramPeerKind? SenderKind { get; init; }
    public SourcePeerId? SenderId { get; init; }
    public string? SenderDisplay { get; init; }
    public bool? Outgoing { get; init; }
    public SourceMessageId? ReplyTo { get; init; }
    public TelegramPeerKind? ReplyPeerKind { get; init; }
    public SourcePeerId? ReplyPeer { get; init; }
    public string? ReplyQuote { get; init; }
    public int? TopicId { get; init; }
    public CaptureBatch Batch { get; init; } = null!;
    public Message Message { get; init; } = null!;
}

internal sealed class ArchivedPollSnapshot : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public long PollId { get; init; }
    public CaptureBatchId BatchId { get; init; }
    public int Ordinal { get; init; }
    public string Detail { get; init; } = "";
    public CaptureBatch Batch { get; init; } = null!;
}

internal sealed class ArchivedReactionSnapshot : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PeerId { get; init; }
    public SourceMessageId SourceId { get; init; }
    public CaptureBatchId BatchId { get; init; }
    public int Ordinal { get; init; }
    public bool Earlier { get; init; }
    public string Counts { get; init; } = "";
    public CaptureBatch Batch { get; init; } = null!;
}

internal sealed class ArchivedTranscript : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public long Id { get; init; }
    public MediaRevisionId MediaId { get; init; }
    public Guid Delivery { get; init; }
    public TranscriptState State { get; init; }
    public string Source { get; init; } = "";
    public string? Body { get; init; }
    public string? Language { get; init; }
    public long ObservedAt { get; init; }
    public MediaRevision Media { get; init; } = null!;
}

internal sealed class ObservationResolution : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public ObservationId ObservationId { get; init; }
    public ResolutionId Id { get; init; }
    public ObservationDisposition Disposition { get; init; }
    public byte[] Evidence { get; init; } = [];
    public long At { get; init; }
}

internal sealed class CurrentConversation : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public MessageId MessageId { get; init; }
    public PeerId PeerId { get; init; }
    public SourceMessageId SourceId { get; init; }
    public ObservationId ObservationId { get; set; }
    public long? SentAt { get; set; }
    public int? TopicId { get; set; }
    public MessageObservationRow Observation { get; set; } = null!;
}

internal sealed class SearchDocument : IAccountRow
{
    public SearchDocumentId Id { get; init; }
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PeerId { get; init; }
    public MessageId MessageId { get; init; }
    public SourceMessageId SourceId { get; init; }
    public ObservationId ObservationId { get; set; }
    public string Body { get; set; } = "";
    public bool Deleted { get; set; }
    public long? SentAt { get; set; }
    public int? TopicId { get; set; }
}

internal sealed class MediaRevision : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public MediaRevisionId Id { get; init; }
    public ObservationId ObservationId { get; init; }
    public int Position { get; init; }
    public CapturedMediaKind Kind { get; init; }
    public SourceMediaId? SourceId { get; init; }
    public string? SourceVariant { get; init; }
    public MediaRevisionId? PriorIdenticalRevisionId { get; init; }
    public string? Mime { get; init; }
    public string? FileName { get; init; }
    public long? Length { get; init; }
    public ArchivedMediaKind? DisplayKind { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? DurationSeconds { get; init; }
    public byte[]? Thumbnail { get; init; }
    public byte[]? ProtectedLocator { get; init; }
    public byte[]? ProtectedMetadata { get; init; }
    public MessageObservationRow Observation { get; init; } = null!;
    public MediaAcquisition? Acquisition { get; set; }
}

internal sealed class MediaAcquisition : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public MediaRevisionId MediaId { get; init; }
    public ArchiveJobId JobId { get; init; }
    public BlobId BlobId { get; set; }
    public MediaRecoveryPhase Phase { get; set; } = MediaRecoveryPhase.Receiving;
    public long Received { get; set; }
    public long Checked { get; set; }
    public byte[] Digest { get; set; } = new byte[32];
    public long Reserved { get; set; }
    public bool Damaged { get; set; }
    public ArchiveJobCondition? Outcome { get; set; }
    public long? OutcomeAt { get; set; }
    public PeerId? WaitingPeerId { get; set; }
    public int SourceFailures { get; set; }
    public long? AvailableAt { get; set; }
    public JobAttemptId? PublishedAttemptId { get; set; }
    public JobOwnerId? PublishedOwner { get; set; }
    public OwnershipGeneration? PublishedGeneration { get; set; }
    public PolicyRevision? PublishedPolicyRevision { get; set; }
    public ControlRevision? PublishedControlRevision { get; set; }
    public MediaObjectKey? PublishedStorageKey { get; set; }
    public byte[]? PublishedDigest { get; set; }
    public byte[]? RefreshedLocator { get; set; }
    public OriginalPreviewType? Preview { get; set; }
    public int? VerifiedWidth { get; set; }
    public int? VerifiedHeight { get; set; }
    public string? DisplayAlt { get; set; }
    public Blob Blob { get; set; } = null!;
}

internal sealed class Blob : IAccountRow
{
    public bool OriginalConsolidationDeferred { get; set; }
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public BlobId Id { get; init; }
    public MediaObjectKey StorageKey { get; init; } = null!;
    public long? ContentLength { get; set; }
    public byte[]? ContentSha256 { get; set; }
    public bool? Canonical { get; set; }
    public bool Retired { get; set; }
    public long VerificationRevision { get; set; }
}

internal sealed class VerifiedChunk : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public BlobId BlobId { get; init; }
    public long Offset { get; init; }
    public int Length { get; init; }
    public byte[] Digest { get; init; } = [];
    internal MediaChunk ToChunk() => new(Offset, Length, System.Collections.Immutable.ImmutableArray.Create(Digest));
}
