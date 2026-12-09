using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

internal readonly record struct ArchiveTopicId(Guid Value);
internal sealed record TopicConnection(Guid Id, string Name);
internal sealed record ArchiveTopicSummary(Guid Id, string Name, IReadOnlyList<TopicConnection> Connections);

/// <summary>A message observation and, when used as evidence, an exact retained attachment revision.</summary>
internal sealed record TopicEvidenceReference(
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] long Account,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] long Chat,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] long Message,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] long Observation,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)] long? MediaRevision = null);

/// <summary>A short reported claim supported by observations from a single named connection.</summary>
internal sealed record TopicClaim(string Text, TopicEvidenceReference[] Evidence);

/// <summary>The completed read checkpoint and the claims delivered for its named connection.</summary>
internal sealed record TopicDeliveryInput(string Checkpoint, TopicClaim[] Claims);

internal sealed record TopicPosition(Guid Topic, Guid Connection, Guid Token, Guid? PreviousDelivery, long GrantRevision,
    string ScopeDigest, long Through);

// After is present only on the encrypted continuation sent between scan pages.
internal sealed record TopicCheckpoint(TopicPosition Position, long? After);

internal sealed record TopicDelivery(TopicPosition Checkpoint, TopicClaim[] Claims);
internal sealed record TopicObservation(long Account, long Chat, long Message, long Observation, string? Text, bool Deleted,
    bool PreviouslyObserved, ReaderProvenance Provenance, ReaderResolution Resolution, long? SentAt, long? EditedAt, long ObservedAt);
internal sealed record TopicResumeSnapshot(Guid? PreviousDelivery, DateTimeOffset? ConfirmedAt, IReadOnlyList<TopicClaim> PriorClaims,
    bool PriorEvidenceIncomplete, bool ScopeChanged, bool NeedsFreshLookup, bool KnownCaptureGap, string ScopeDigest,
    long Through, long? NextAfter, IReadOnlyList<TopicObservation> Observations);

internal sealed class ArchiveTopicConflictException : InvalidOperationException;
