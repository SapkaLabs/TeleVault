global using WorkspaceId = TeleVault.Data.ArchiveKey<TeleVault.Data.Workspace>;
global using ApplicationUserId = TeleVault.Data.ArchiveKey<TeleVault.Data.ApplicationUser>;
global using TelegramAccountId = TeleVault.Data.ArchiveKey<TeleVault.Data.TelegramAccount>;
global using TelegramUserId = TeleVault.Data.ArchiveKey<TeleVault.Data.TelegramUserIdentity>;
global using PeerId = TeleVault.Data.ArchiveKey<TeleVault.Data.Peer>;
global using SourcePeerId = TeleVault.Data.ArchiveKey<TeleVault.Data.SourcePeerIdentity>;
global using MessageId = TeleVault.Data.ArchiveKey<TeleVault.Data.Message>;
global using SourceMessageId = TeleVault.Data.ArchiveKey<TeleVault.Data.SourceMessageIdentity>;
global using SourceMediaId = TeleVault.Data.ArchiveKey<TeleVault.Data.SourceMediaIdentity>;
global using SourceStreamId = TeleVault.Data.ArchiveKey<TeleVault.Data.SourceStreamIdentity>;
global using ObservationId = TeleVault.Data.ArchiveKey<TeleVault.Data.MessageObservationRow>;
global using BlobId = TeleVault.Data.ArchiveKey<TeleVault.Data.Blob>;
global using CaptureBatchId = TeleVault.Data.ArchiveKey<TeleVault.Data.CaptureBatch>;
global using CaptureReceipt = TeleVault.Data.ArchiveKey<TeleVault.Data.SourceCheckpoint>;
global using ArchiveJobId = TeleVault.Data.ArchiveKey<TeleVault.Data.ArchiveJob>;
global using JobAttemptId = TeleVault.Data.ArchiveKey<TeleVault.Data.JobAttempt>;
global using BrowserSequence = TeleVault.Data.ArchiveKey<TeleVault.Data.BrowserNotification>;
global using SecurityAuditId = TeleVault.Data.ArchiveKey<TeleVault.Data.SecurityAuditEvent>;
global using PolicyRevision = TeleVault.Data.ArchiveKey<TeleVault.Data.CapturePolicyRevision>;
global using ControlRevision = TeleVault.Data.ArchiveKey<TeleVault.Data.AccountControl>;
global using OwnershipGeneration = TeleVault.Data.ArchiveKey<TeleVault.Data.OwnershipTerm>;
global using CoverageId = TeleVault.Data.ArchiveKey<TeleVault.Data.CoverageInterval>;
global using SearchDocumentId = TeleVault.Data.ArchiveKey<TeleVault.Data.SearchDocument>;
global using PeerSearchDocumentId = TeleVault.Data.ArchiveKey<TeleVault.Data.PeerSearchDocument>;
global using ResolutionId = TeleVault.Data.ArchiveKey<TeleVault.Data.ObservationResolution>;
global using CaptureDeliveryId = TeleVault.Data.ArchiveToken<TeleVault.Data.CaptureBatch>;
global using RegistrationRevision = TeleVault.Data.ArchiveToken<TeleVault.Data.TelegramRegistration>;
global using SessionAttemptId = TeleVault.Data.ArchiveToken<TeleVault.Data.TelegramSession>;
global using JobOwnerId = TeleVault.Data.ArchiveToken<TeleVault.Data.JobAttempt>;
global using BrowserStreamEpoch = TeleVault.Data.ArchiveToken<TeleVault.Data.BrowserStream>;

namespace TeleVault.Data;

// Closed generic types keep independently assigned identifiers distinct throughout the model.
internal readonly record struct ArchiveKey<T>(long Value)
{
    public static bool operator <(ArchiveKey<T> left, ArchiveKey<T> right) => left.Value < right.Value;
    public static bool operator >(ArchiveKey<T> left, ArchiveKey<T> right) => left.Value > right.Value;
    public static bool operator <=(ArchiveKey<T> left, ArchiveKey<T> right) => left.Value <= right.Value;
    public static bool operator >=(ArchiveKey<T> left, ArchiveKey<T> right) => left.Value >= right.Value;
}

internal readonly record struct ArchiveToken<T>(Guid Value);

internal sealed class TelegramUserIdentity;
internal sealed class SourcePeerIdentity;
internal sealed class SourceMessageIdentity;
internal sealed class SourceMediaIdentity;
internal sealed class SourceStreamIdentity;
internal sealed class OwnershipTerm;
internal sealed class PeerSearchDocument;
