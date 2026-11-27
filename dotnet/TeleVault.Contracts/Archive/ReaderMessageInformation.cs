namespace TeleVault.Worker.Storage;

internal enum ReaderPinStatus { None, Current, Earlier }
internal sealed record ReaderMessageInformation(ReaderAnchor Anchor, string Account, string Chat, string? Sender,
    string SourceChat, string? SourceSender, long? SentAt, long? EditedAt, long? DeletedAt, long ObservedAt,
    ReaderProvenance Provenance, long Observation, long ContentObservation, int? Topic,
    ReaderPinStatus Pin, long? ReplyTo, ReaderReply? Reply, ReaderForward? Forward,
    IReadOnlyList<ReaderMedia> Media, bool LocalFileActions = false, bool CanVerifyOriginal = false, ReaderAccount? ConnectedAuthor = null,
    IReadOnlyList<ReaderCompressedCopy>? CompressedCopies = null, bool CanSaveCompressedCopy = false);
