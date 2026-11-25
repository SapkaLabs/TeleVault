namespace TeleVault.Worker.Storage;

internal sealed record ReaderPeerIdentity(string Name, ReaderPeerKind? Kind, string? TelegramId, string? Username, string? Bio,
    int? Participants, byte[]? Avatar, bool HasPhotos);
internal sealed record ReaderPeerInfo(string Account, ReaderPeerIdentity Peer, ReaderAnchor? Oldest, int? Topic,
    ReaderArchiveCounts? Counts = null, string? TopicTitle = null, ReaderHistoryCounts? HistoryCounts = null);
internal sealed record ReaderProfilePhoto(long Id, long ObservedAt, byte[]? Thumbnail, bool Current);
internal sealed record ReaderProfilePhotos(int Total, IReadOnlyList<ReaderProfilePhoto> Photos, long? Next, long? Snapshot = null);
