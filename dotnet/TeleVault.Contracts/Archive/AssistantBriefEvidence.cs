namespace TeleVault.Worker.Storage;

internal sealed record AssistantEvidenceMessage(long Account, long Chat, string ChatName, long Message, long Observation,
    string? Text, long? SentAt, long? EditedAt, long ObservedAt, ReaderProvenance Origin, bool Deleted);

internal sealed record AssistantEvidencePage(IReadOnlyList<AssistantEvidenceMessage> Messages, long? Next, bool KnownAccountCaptureGap);
