namespace TeleVault.Worker.Storage;

internal enum ReaderChangeKind { All, Edit, Deletion, Transcript, ReactionWithdrawal }
internal enum ReaderChangePeriod { All, Week, Month }
internal sealed record ReaderChangeFilters(ReaderChangeKind Kind, ReaderChangePeriod Period);
internal sealed record ReaderChangeCursor(long ObservedAt, long Commit, int Ordinal, ReaderChangeKind Kind);
internal sealed record ReaderChangeQuery(long? Chat = null, ReaderChangeFilters? Filters = null, ReaderChangeCursor? Before = null);
internal sealed record ReaderChangeItem(ReaderChangeCursor Cursor, ReaderAnchor Anchor, string ChatName,
    string? Preview, long? Observation, long? Recording, ReaderProvenance Provenance, string? Source, int? Topic = null);
internal sealed record ReaderChangePage(long Account, long? Chat, string? ChatName, ReaderChangeFilters Filters,
    IReadOnlyList<ReaderChangeItem> Items, ReaderChangeCursor? Next, long ThroughCommit, int? Unseen);
internal sealed record ReaderChangeSeen(long ThroughCommit);
internal sealed record ReaderChangeResults(IReadOnlyList<ReaderChangeItem> Items, ReaderChangeCursor? Next, int? Unseen);
