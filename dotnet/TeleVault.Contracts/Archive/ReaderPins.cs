namespace TeleVault.Worker.Storage;

internal sealed record ReaderPin(long Id, ReaderAnchor Anchor, long ObservedAt, bool Active, bool Available, bool Deleted,
    string? Preview, ArchivedMediaKind? MediaKind, int? Topic);
internal sealed record ReaderPinPage(int Total, int Current, IReadOnlyList<ReaderPin> Pins, long? Next);
