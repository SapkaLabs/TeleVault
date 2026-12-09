namespace TeleVault.Worker.Storage;

internal sealed record AssistantEvidenceMessage(long Account, long Chat, string ChatName, long Message, long Observation, long ActivityObservation,
    string? Text, long? SentAt, long? EditedAt, long ObservedAt, ReaderProvenance Origin, bool Deleted, bool HasUnresolvedRevision);

internal sealed record AssistantEvidenceWindow(long Through, long Before);
internal sealed record AssistantEvidencePage(IReadOnlyList<AssistantEvidenceMessage> Messages, long Through, long? Next, bool KnownAccountCaptureGap);
internal sealed record ArchiveMessageReference(long Account, ReaderAnchor Anchor);
