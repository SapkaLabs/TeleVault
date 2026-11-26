namespace TeleVault.Worker.Storage;

internal sealed record ReaderPeerIdentity(string Name, ReaderPeerKind? Kind, string? TelegramId, string? Username, string? Bio,
    int? Participants, byte[]? Avatar, bool HasPhotos);
internal sealed record ReaderPeerInfo(string Account, ReaderPeerIdentity Peer, ReaderAnchor? Oldest, int? Topic,
    ReaderArchiveCounts? Counts = null, string? TopicTitle = null, ReaderHistoryCounts? HistoryCounts = null);
internal sealed record ReaderProfilePhoto(long Id, long ObservedAt, byte[]? Thumbnail, bool Current);
internal sealed record ReaderProfilePhotos(int Total, IReadOnlyList<ReaderProfilePhoto> Photos, long? Next, long? Snapshot = null);

/// <summary>A bounded page of people linked to the selected group in its account archive.</summary>
internal sealed record ReaderGroupProfiles(IReadOnlyList<ReaderGroupProfile> Profiles, string? Next, GroupRosterCoverage? Coverage);

/// <summary>Committed progress for discovery through group messages and membership.</summary>
internal sealed record ReaderGroupProfileProgress(int CapturedProfiles, bool Selected, GroupRosterCoverage? Coverage,
    long? RosterCheckedAt, ReaderGroupProfileBackfill? Backfill);
internal sealed record ReaderGroupProfileBackfill(ArchiveJobStatus Status, long Batches);

/// <summary>Visible profile information and the archive evidence that links the person to the group.</summary>
internal sealed record ReaderGroupProfile(string TelegramId, string? Name, string? Username, string? Bio,
    byte[]? Avatar, bool SeenInMessages, bool SeenInMembership, GroupMembership Membership, GroupMembership LastKnownMembership);

/// <summary>Archived changes for one profile in one authorized group.</summary>
internal sealed record ReaderGroupProfileHistory(IReadOnlyList<ReaderGroupProfileChange> Changes, long? Next);

/// <summary>A distinct observed profile or membership change.</summary>
internal sealed record ReaderGroupProfileChange(long Id, DateTimeOffset ObservedAt, DateTimeOffset? SourceAt, GroupProfileEvidence Evidence,
    GroupMembership? Membership, string? Name, string? Username, string? Bio, byte[]? Avatar);
