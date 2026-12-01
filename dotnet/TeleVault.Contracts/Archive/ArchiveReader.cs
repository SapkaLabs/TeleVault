using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

internal sealed record ReaderAccount(long Id, string Name);

internal enum DashboardConnection { Disconnected, SigningIn, Connected, Interrupted, Revoking }
internal enum DashboardCaptureState { Off, Paused, Waiting, Receiving, Backfilling, Interrupted, Stale }
internal enum DashboardCaptureRetryScope { LiveCapture, Connection, Telegram, Peer, OriginalTransfer }
internal sealed record DashboardCaptureRetry(DateTimeOffset At, DashboardCaptureRetryScope Scope);

/// <summary>Capture and authorization status for one account the application user can read.</summary>
internal sealed record DashboardAccount(long Id, string Name, DashboardConnection Connection, DashboardCaptureState Capture,
    int SelectedChats, bool NeedsAttention, long? BackfillBatches, DateTimeOffset? LastCaptureAt,
    ReaderProvenance? LastCaptureKind = null, DashboardMediaWork? Media = null, DateTimeOffset? LastStatisticsAt = null,
    DateTimeOffset? LastCaptureCheckAt = null, CaptureCoverage? LastCaptureCoverage = null,
    [property: JsonIgnore] LiveCaptureAuthority? CaptureAuthority = null, MediaProcessingStatus? Processing = null,
    DateTimeOffset? LastSuccessfulContactAt = null, DateTimeOffset? LastCommittedChangeAt = null,
    DashboardCaptureRetry? CaptureRetry = null, bool HasKnownCaptureGap = false, bool CaptureWorkNeedsReview = false);
internal sealed record DashboardMediaWork(int Queued, int Running, int Verified, int SourceUnavailable, int Attention,
    long BytesPerSecond = 0, DashboardMediaActivity? Activity = null, DateTimeOffset? SampledAt = null, bool ReportsStale = false, long UncommittedBytes = 0)
{
    internal static DashboardMediaWork Empty { get; } = new(0, 0, 0, 0, 0, Activity: new(DashboardMediaPhase.Idle));
}
internal enum DashboardMediaPhase { Receiving, Verifying, RetryWait, Queued, Paused, Idle }
internal sealed record DashboardMediaActivity(DashboardMediaPhase Phase, long Received = 0, long? Expected = null,
    DateTimeOffset? LastDataAt = null, DateTimeOffset? RetryAt = null, int ReceivingFiles = 0);

/// <summary>A sample of the authorized accounts in the current workspace.</summary>
internal sealed record ReaderDashboard(IReadOnlyList<DashboardAccount> Accounts, DateTimeOffset SampledAt, bool TranscriptConnectorReady = false);
internal enum ReaderPeerKind { Person = 1, Group = 2, Channel = 3 }

internal record ReaderChat(long Account, string AccountName, long Chat, string Name, bool Selected,
    long DesiredRevision, long AppliedRevision, ReaderPeerKind? PeerKind);

internal sealed record ReaderRosterChat(long Account, string AccountName, long Chat, string Name, bool Selected,
    long DesiredRevision, long AppliedRevision, ReaderPeerKind? PeerKind, string? Preview, long? SourceTime)
    : ReaderChat(Account, AccountName, Chat, Name, Selected, DesiredRevision, AppliedRevision, PeerKind);

internal sealed record ReaderRosterCursor(long Time, long Chat);
internal sealed record ReaderRoster(IReadOnlyList<ReaderRosterChat> Chats, ReaderRosterCursor? Next);
internal sealed record ReaderFolder(int Id, string Name, string? Emoji, int ChatCount);
internal sealed record ReaderChatGroups(IReadOnlyList<ReaderFolder> Folders, int ArchivedCount);
internal sealed record ReaderArchiveCounts(long Chats, long Messages, long Media, long Originals, long OriginalBytes, long? OldestSentAt);
internal sealed record ReaderArchiveStatistics(ReaderArchiveCounts Counts, DateTimeOffset SampledAt, bool CanViewStorage = false);

internal enum ReaderMigrationState { Verified, Inherited, KeptUnselected, Unverified, NeedsSelection }

internal sealed record ReaderMigration(long Predecessor, string PredecessorName, long? Successor, string? SuccessorName,
    ReaderMigrationState State)
{
    internal long? RelatedChat(long chat) =>
        State is ReaderMigrationState.Verified or ReaderMigrationState.Inherited or ReaderMigrationState.KeptUnselected &&
        Successor is { } successor ? chat == Predecessor ? successor : Predecessor : null;
}

internal sealed record ReaderSnapshotMessage(long Id, string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SourceChat);

internal sealed record ReaderSnapshot(IReadOnlyList<ReaderChat> Chats, IReadOnlyList<ReaderSnapshotMessage> Messages,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReaderMigration? Migration, ArchiveCursor Cursor);

internal sealed record ReaderAnchor(long Chat, long Message);
internal sealed record ReaderTelegramLinkTarget(long Chat, long Message, int? Topic);

internal enum ReaderTimelinePage { Latest, Before, After, Around }

internal sealed record ReaderTimelineQuery(ReaderTimelinePage Page, ReaderAnchor? Anchor = null, ReaderAnchor? SeenThrough = null,
    int? Topic = null);

internal enum ReaderMediaAvailability { Pending, Downloading, Waiting, Paused, Repair, Unavailable, Available, Filtered, RetryScheduled, Failed }
internal sealed record ReaderMedia(long Id, string? Name, string? Preview, ReaderMediaAvailability State,
    ArchivedMediaKind? Kind = null, long? Length = null, int? Width = null, int? Height = null, double? DurationSeconds = null,
    ArchiveJobCondition? Condition = null, [property: JsonIgnore] string? ComparisonKey = null,
    ReaderTranscriptSummary? Transcript = null, string? Mime = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool HasRetainedOriginal = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Position = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool HasThumbnail = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? DownloadAssessmentAt = null);
internal sealed record ReaderReply(ReaderAnchor? Anchor, string? Sender, string? Excerpt, bool Deleted, int? Topic = null);
internal sealed record ReaderForward(string? SourceName, ReaderAnchor? Anchor, int? Topic = null);
internal sealed record ReaderForwardSource(TelegramPeerKind? Kind, long? Peer, long? Post);
internal sealed record ReaderLocationMap(long Media, double Latitude, double Longitude, long? PositionAt, long ObservedAt,
    int? Width, int? Height);

internal sealed record ReaderMessage(ReaderAnchor Anchor, long Observation, string? Text, long? SentAt, long? EditedAt,
    long? ObservedAt, string? Sender, bool? Outgoing, long? ReplyTo, bool Deleted, long Revisions, IReadOnlyList<ReaderMedia> Media,
    string? SenderKey = null, IReadOnlyList<ArchivedTextEntity>? Entities = null, ReaderReply? Reply = null,
    string? Album = null, ReaderForward? Forward = null, ArchivedMediaKind? DeletedMediaKind = null,
    [property: JsonIgnore] ReaderForwardSource? ForwardSource = null,
    ArchivedMessageDetail? Detail = null, bool DetailChanged = false, long? DetailObservedAt = null,
    [property: JsonIgnore] long? PollId = null, ReaderReactionSnapshot? Reactions = null, bool DetailRecovered = false,
    ReaderAccount? ConnectedAuthor = null, long? DetailRecoveredAt = null, bool PollHistoryAvailable = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReaderLocationMap? EarlierMap = null,
    [property: JsonIgnore] TelegramPeer? ReplyPeer = null, [property: JsonIgnore] CapturedReplyQuote? ReplyQuote = null);

internal sealed record ReaderTimeline(long Account, long Chat, ReaderChat Summary, IReadOnlyList<ReaderMessage> Rows,
    bool Older, bool Newer, ReaderAnchor? Newest, ReaderMigration? Migration, int Arrivals = 0, int? Topic = null,
    IReadOnlyDictionary<string, ReaderCustomEmoji>? Emoji = null, ReaderAnchor? Oldest = null);
internal sealed record ReaderForumTopic(int Id, string Title, int? IconColor, string? IconEmoji, bool Pinned, bool Closed, int Messages);
internal sealed record ReaderForum(bool Forum, IReadOnlyList<ReaderForumTopic> Topics, IReadOnlyDictionary<string, ReaderCustomEmoji>? Emoji = null);
internal sealed record ReaderCalendar(IReadOnlyList<int> ActiveDays);
internal sealed record ReaderCalendarJump(ReaderAnchor? Anchor, long? SentAt, bool FollowingDay);

internal enum ReaderProvenance { Legacy = 0, Live = 1, Backfill = 2, Reconciliation = 3 }
internal enum ReaderResolution { Confirmed, Historical, Unresolved }
internal sealed record ReaderRevision(long Id, string? Text, long? SentAt, long? EditedAt, long? SeenAt, string? Sender,
    ReaderProvenance Provenance, ReaderResolution Resolution, bool Deleted, IReadOnlyList<ReaderMedia> Media,
    IReadOnlyList<ArchivedTextEntity>? Entities = null, ArchivedMessageDetail? Detail = null, string? MediaSignature = null);
internal sealed record ReaderHistory(long Account, ReaderAnchor Anchor, IReadOnlyList<ReaderRevision> Revisions, long? Next,
    long? CurrentObservation = null, bool FirstSeenEdited = false, IReadOnlyDictionary<string, ReaderCustomEmoji>? Emoji = null,
    bool HasEarlier = false, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CanVerifyOriginal = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LocalFileActions = false);
internal sealed record ReaderPollCursor(long Batch, int Ordinal);
internal sealed record ReaderPollObservation(ReaderPollCursor Cursor, long ObservedAt, ArchivedMessageDetail Detail);
internal sealed record ReaderPollHistory(IReadOnlyList<ReaderPollObservation> Observations, ReaderPollCursor? Next);
internal sealed record ReaderReactionCursor(long Batch, int Ordinal);
internal sealed record ReaderReactionSnapshot(ReaderReactionCursor Cursor, long ObservedAt, ReaderProvenance Provenance,
    IReadOnlyList<ArchivedReactionCount> Counts, bool Earlier);
internal sealed record ReaderReactionHistory(IReadOnlyList<ReaderReactionSnapshot> Observations, ReaderReactionCursor? Next,
    IReadOnlyDictionary<string, ReaderCustomEmoji>? Emoji = null);
internal sealed record ReaderEditPreview(string? Text, long? ObservedAt);
internal sealed record ReaderEditedCursor(long EditedAt, long Observation);
internal sealed record ReaderEditedMessage(ReaderAnchor Anchor, long Observation, string? Text, long EditedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Topic = null);
internal sealed record ReaderEditedPage(int Count, IReadOnlyList<ReaderEditedMessage> Messages, ReaderEditedCursor? Next);
internal sealed record ReaderHistoryCounts(int Edited, int Deleted);
internal sealed record ReaderDeletedCursor(long ObservedAt, long Observation);
internal sealed record ReaderDeletedMessage(ReaderAnchor Anchor, long Observation, string? Text, long ObservedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Topic = null);
internal sealed record ReaderDeletedPage(int Count, IReadOnlyList<ReaderDeletedMessage> Messages, ReaderDeletedCursor? Next);

internal enum ReaderMediaCategory { Visual, Audio, Files }
internal sealed record ReaderArchivedLinkTarget(long Account, long Chat, long Message, int? Topic);
internal sealed record ReaderGalleryItem(ReaderAnchor Anchor, string? Sender, long? SentAt, long? DeletedAt, string? Caption,
    IReadOnlyList<ArchivedTextEntity>? Entities, ReaderMedia Media, int? Topic);
internal sealed record ReaderSharedMedia(IReadOnlyList<ReaderMediaCategory> Categories, ReaderMediaCategory? Category,
    IReadOnlyList<ReaderGalleryItem> Items, long? Next,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LocalFileActions = false);

internal enum ReaderTagScope { Chat = 1, Mine, All }
internal sealed record ReaderSearchQuery(string Text, long? Chat = null, long? After = null, long? ChatAfter = null,
    ReaderTagScope? TagScope = null, long? TranscriptAfter = null, int? Topic = null);
internal sealed record ReaderChatHit(long Id, string Name);
internal sealed record ReaderSearchHit(long Key, ReaderAnchor Anchor, long Observation, string ChatName, string Text, long? SentAt, bool Deleted,
    int? Topic = null);
internal sealed record ReaderSearchResult(long Account, IReadOnlyList<ReaderChatHit> Chats, IReadOnlyList<ReaderSearchHit> Messages,
    long MessageCount, long ChatCount, long? ChatNext, long? Next, IReadOnlyList<ReaderTranscriptHit>? Transcripts = null,
    long TranscriptCount = 0, long? TranscriptNext = null);

internal enum ReaderTheme { System = 1, Light = 2, Dark = 3 }
internal sealed record ReaderPreferences(long? Account, long? Chat, bool MissingTarget, ReaderTheme Theme, long ThemeRevision);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ReaderPreferenceChange.Location), "location")]
[JsonDerivedType(typeof(ReaderPreferenceChange.SetTheme), "theme")]
internal abstract record ReaderPreferenceChange
{
    internal sealed record Location(long Account, long? Chat = null) : ReaderPreferenceChange;
    internal sealed record SetTheme(ReaderTheme Theme, long ExpectedRevision) : ReaderPreferenceChange;
}

internal sealed class ReaderPreferenceConflictException() : InvalidOperationException("The reader setting revision changed.");

internal sealed record ReaderOriginal(MediaObjectKey Key, long Length, ImmutableArray<byte> Digest,
    OriginalPreviewType? Preview, string? FileName, long VerificationRevision = 0);
