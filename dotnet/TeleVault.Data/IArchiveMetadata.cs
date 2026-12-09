using System.Collections.Immutable;
using TeleVault.Contracts;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal interface IArchiveMetadata : ICaptureArchive, IArchiveOriginals, IDisposable
{
    ArchiveIdentity Identity { get; }
    AdministratorCredentials? ReadAdministrator();
    bool TrySetAdministrator(AdministratorCredentials? expected, AdministratorCredentials updated);
    WorkspaceAccess? ReadWorkspaceAccess(long workspace, long applicationUser);
    ArchiveSourceSettings ReadArchiveSourceSettings(Principal owner);
    Guid SetArchiveMcpToken(Principal owner, Guid tokenId, string? digest);
    bool SetDefaultArchiveSource(Principal owner, bool enabled);
    ArchiveSource SaveArchiveSource(Principal owner, Guid id, long? revision, string name, IReadOnlyList<GrantedChat> chats);
    ArchiveMcpToken? ReadArchiveMcpToken(string digest);
    IReadOnlyList<ArchiveSourceSummary> DiscoverArchiveSources(ArchiveMcpToken token);
    (ArchiveSourceIdentity Identity, WorkspaceAccess Access) ReadArchiveSourceAccess(ArchiveMcpToken token, ArchiveSourceId source);
    IReadOnlyList<ArchiveSourceChatSummary> ReadArchiveSourceChats(ArchiveSourceIdentity source, GrantedChat? after, int count);
    AssistantAttachmentData ReadAssistantAttachment(AccountArchive scope, ReaderAnchor anchor, long observation, MediaRevisionId revision);
    ReaderTranscriptRevision? ReadAssistantTranscript(AccountArchive scope, ReaderAnchor anchor, long observation, MediaRevisionId revision);
    IReadOnlyList<ArchiveTopicSummary> ReadArchiveTopics(Principal owner);
    ArchiveTopicSummary CreateArchiveTopic(Principal owner, ArchiveTopicId id, string name, Guid[] connections);
    void ForgetArchiveTopic(Principal owner, ArchiveTopicId id);
    bool HasArchiveTopicConfirmation(Principal owner, ArchiveTopicId id, Guid confirmation, string requestDigest);
    void RecordDeliveredTopicAnswer(Principal owner, ArchiveTopicId id, Guid confirmation, string requestDigest,
        TopicDelivery[] sources, CancellationToken cancellation);
    TopicResumeSnapshot ReadArchiveTopic(Principal principal, ArchiveSourceIdentity connection, long grantRevision, ArchiveTopicId id,
        TopicCheckpoint? continuation, CancellationToken cancellation);
    void AdmitArchiveTopicRead(Principal principal, ArchiveSourceIdentity connection, long grantRevision, ArchiveTopicId id,
        TopicResumeSnapshot page);
    bool ReadKnownCaptureGap(AccountArchive scope);
    AssistantEvidencePage ReadAssistantBriefEvidence(ArchiveSourceIdentity source, AssistantEvidenceWindow? window, CancellationToken cancellation);
    IReadOnlyDictionary<ArchiveMessageReference, Guid> GetOrCreateReaderMessageLinks(Principal principal,
        IReadOnlyList<ArchiveMessageReference> targets, CancellationToken cancellation);
    IReadOnlyList<LocalReaderAccount> ReadLocalReaders(long workspace, long? reader = null);
    LocalReaderCredentials? ReadLocalReaderCredentials(long workspace, string name);
    LocalReaderAccount CreateLocalReader(long workspace, long owner, string name, string passwordHash, IReadOnlyList<LocalReaderGrant> grants);
    LocalReaderAccount UpdateLocalReader(long workspace, long owner, long reader, long revision, bool active,
        string? passwordHash, IReadOnlyList<LocalReaderGrant> grants);

    void RecoverBulkWork(AccountArchive scope);
    void SuspendBulkWork(AccountArchive scope);
    Task RenewBulkClaimUntilAsync(LiveCaptureAuthority authority, long job, long attempt, CancellationToken completed);
    (string Connection, bool KnownGap)? ReadTelegramCaptureHealth(AccountArchive scope);
    bool TryApplyTelegramPolicy(LiveCaptureAuthority authority);
    void MarkTelegramCaptureInterrupted(LiveCaptureAuthority authority);
    void FenceTelegramCapture(AccountArchive scope);
    void ScheduleTelegramReconciliation(LiveCaptureAuthority authority);
    bool IsMediaStoreInitialized();
    void MarkMediaStoreInitialized();
    SqliteRuntime ReadRuntime();
    ArchiveMediaTransfer? TryClaimMediaTransfer(LiveCaptureAuthority authority, long freeBytes);
    MediaChatTarget? ReadMediaClaimChat(LiveCaptureAuthority authority);
    MediaClaimResult ClaimMediaTransfer(LiveCaptureAuthority authority, long freeBytes, MediaChatTarget? checkedChat,
        TelegramChatReadAccess? readAccess);
    IReadOnlyList<MediaChatTarget> ReadWaitingMediaChats(LiveCaptureAuthority authority, long after);
    bool WakeMediaChat(LiveCaptureAuthority authority, MediaChatTarget target, TelegramChatReadAccess readAccess);
    RetryArchiveJob RecheckMediaStorage(long workspace, long job, long freeBytes);
    bool TryCommitMediaChunk(ArchiveMediaTransfer transfer, MediaChunk? chunk, bool complete, ImmutableArray<byte> reference,
        OriginalPreviewType? preview = null, string? displayAlt = null);
    bool TryCommitMediaVerification(ArchiveMediaTransfer transfer);
    void DeferMediaTransfer(ArchiveMediaTransfer transfer, ArchiveJobCondition? condition, DateTimeOffset? retryAt = null);
    DateTimeOffset? DeferTimedOutMediaTransfer(ArchiveMediaTransfer transfer, DateTimeOffset retryAt);
    IReadOnlyList<ReaderAccount> ReadReaderAccounts(long workspace, long applicationUser);
    Guid GetOrCreateReaderMessageLink(AccountArchive scope, ReaderAnchor anchor);
    ReaderArchivedLinkTarget ResolveReaderMessageLink(long workspace, long applicationUser, Guid handle);
    IReadOnlyList<DashboardAccount> ReadDashboardAccounts(long workspace, long applicationUser);
    long DownloadRevision { get; }
    IReadOnlyDictionary<long, DashboardMediaWork> ReadDownloadWork(long workspace, int maximumAccounts = 256);
    ReaderSnapshot ReadReaderSnapshot(long workspace, long applicationUser, (long Account, long Chat)? conversation = null);
    ReaderRoster ReadReaderRoster(AccountArchive scope, long applicationUser, ReaderRosterCursor? after, int? folder = null, bool archived = false);
    ReaderChatGroups ReadReaderChatGroups(AccountArchive scope, long applicationUser);
    ReaderPollHistory ReadReaderPollHistory(AccountArchive scope, ReaderAnchor anchor, ReaderPollCursor? after);
    ReaderReactionHistory ReadReaderReactionHistory(AccountArchive scope, ReaderAnchor anchor, ReaderReactionCursor? after);
    ReaderChangePage ReadChanges(AccountArchive scope, long user, ReaderChangeQuery query, DateTimeOffset now);
    void SaveChangeFilters(AccountArchive scope, long user, ReaderChangeFilters filters);
    void MarkChangesSeen(AccountArchive scope, long user, long throughCommit);
    long? TryRetainTranscript(LiveCaptureAuthority authority, MediaRevisionId revision, Guid delivery, long? expected, TranscriptResult result, MediaManifest? original = null);
    ReaderTranscriptPage ReadTranscript(AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision, long? after);
    long? FirstExportDate(AccountArchive scope, long chat);
    OwnMessagePreviewTarget ReadOwnMessagePreviewTarget(AccountArchive scope, long chat);
    OwnMessageCleanup BeginOwnMessageCleanup(AccountArchive scope, long chat, long actor, OwnMessageWindow window, DateTimeOffset now);
    OwnMessageCleanup? ReadOwnMessageCleanup(AccountArchive scope, long? chat = null, Guid? id = null);
    OwnMessageCleanup? ReadActiveOwnMessageCleanup(AccountArchive scope);
    OwnMessageCleanup? TrySaveOwnMessageCleanup(AccountArchive scope, OwnMessageCleanup expected, OwnMessageCleanup proposed);
    IReadOnlyDictionary<int, IReadOnlyList<OwnMessageBackup>> ReadOwnMessageBackups(
        AccountArchive scope, long chat, IReadOnlyList<OwnMessageCandidate> candidates);
    void VisitChatExport(AccountArchive scope, long chat, ChatExportSelection selection, int maximum,
        Action<ChatExportHeader> header, Action<ChatExportMessage> message, CancellationToken cancellation,
        Action<IReadOnlyList<ReaderAnchor>>? anchors = null);
    ReaderArchiveCounts ReadReaderArchiveCounts(AccountArchive scope, long? chat, int? topic = null);
    (ArchiveCursor Cursor, ReaderArchiveCounts? Counts, bool Cacheable) ReadReaderStatistics(AccountArchive scope, long? chat,
        ArchiveCursor? cached, long applicationUser);
    ReaderTelegramLinkTarget ResolveTelegramMessageLink(AccountArchive scope, TelegramMessageLink link, long? chat = null, int? topic = null,
        long? applicationUser = null);
    ReaderEditPreview? ReadPreviousEdit(AccountArchive scope, ReaderAnchor anchor, long current);
    ReaderEditedPage ReadEditedMessages(AccountArchive scope, long chat, string? text, ReaderEditedCursor? after, long? applicationUser = null);
    ReaderDeletedPage ReadDeletedMessages(AccountArchive scope, long chat, string? text, ReaderDeletedCursor? after, long? applicationUser = null);
    ReaderHistoryCounts ReadHistoryCounts(AccountArchive scope, long chat, long? applicationUser = null);
    ReaderTimeline ReadReaderTimeline(AccountArchive scope, long chat, ReaderTimelineQuery query, long? applicationUser = null,
        ArchiveSourceId? source = null);
    ReaderCalendar ReadReaderCalendar(AccountArchive scope, long chat, DateOnly month, TimeZoneInfo zone, int? topic, long? applicationUser = null);
    ReaderCalendarJump FindReaderCalendarAnchor(AccountArchive scope, long chat, DateOnly? day, TimeZoneInfo zone, int? topic, long? applicationUser = null);
    ReaderHistory ReadReaderHistory(AccountArchive scope, ReaderAnchor anchor, long? after, long? around = null);
    ReaderHistory ReadReaderHistory(Principal principal, AccountArchive scope, ReaderAnchor anchor, long? after, long? around);
    ReaderHistory ReadRetainedObservation(AccountArchive scope, ReaderAnchor anchor, long? observation);
    ReaderSharedMedia ReadSharedMedia(AccountArchive scope, long chat, long? after, ReaderMediaCategory? category, string? filter, int? topic,
        long? applicationUser = null);
    ReaderPinPage ReadPins(AccountArchive scope, long chat, bool current, long? before, int? topic);
    ReaderForum ReadForum(AccountArchive scope, long chat);
    bool TryRetainCompressedCopy(LiveCaptureAuthority authority, MediaRevisionId revision, Guid delivery,
        MediaManifest original, byte[] verifiedBytes);
    byte[] ReadCompressedCopy(AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision, long applicationUser,
        CancellationToken cancellation);
    long QueryRevision { get; }
    ReaderPeerInfo ReadPeerInformation(AccountArchive scope, long chat, long? message, int? topic, long? applicationUser = null, CancellationToken cancellation = default);
    ReaderGroupProfiles ReadGroupProfiles(AccountArchive scope, long chat, long? after, long applicationUser, CancellationToken cancellation = default);
    ReaderGroupProfileProgress ReadGroupProfileProgress(AccountArchive scope, long chat, long applicationUser, CancellationToken cancellation);
    ReaderGroupProfileHistory ReadGroupProfileHistory(AccountArchive scope, long chat, long user, long? before, long applicationUser, CancellationToken cancellation = default);
    ReaderProfilePhotos ReadPeerPhotos(AccountArchive scope, long chat, long? message, long? before, long? snapshot, long? applicationUser = null);
    ReaderMessageInformation ReadMessageInformation(AccountArchive scope, ReaderAnchor anchor, long? applicationUser = null, CancellationToken cancellation = default);
    ReaderWallpaper ReadWallpaper(long workspace, long user);
    void WriteWallpaper(long workspace, long user, ReaderWallpaper value);
    bool ReadNotifications(long workspace, long user);
    void WriteNotifications(long workspace, long user, bool enabled);
    ReaderStatisticsPreference ReadStatisticsPreference(long workspace, long user);
    void WriteStatisticsPreference(long workspace, long user, ReaderStatisticsPreferenceChange value);
    long ReadVerifiedMediaBytes(long workspace);
    IOriginalDigestTally OpenOriginalDigestTally();
    OriginalConsolidationExclusions CountOriginalConsolidationExclusions(AccountArchive scope, CancellationToken cancellation = default);
    IReadOnlyList<OriginalDuplicateGroup> ReadOriginalDuplicateGroups(AccountArchive scope, OriginalDuplicateGroup? after, int limit,
        CancellationToken cancellation = default);
    IReadOnlyList<long> ReadOriginalDuplicatePaths(AccountArchive scope, OriginalDuplicateGroup group, long after, int limit,
        CancellationToken cancellation = default);
    OriginalConsolidationCandidate? ReadConsolidationCandidate(AccountArchive scope, long blob, OriginalDuplicateGroup group,
        CancellationToken cancellation = default);
    IReadOnlyList<OriginalConsolidationUpgrade> ReadOriginalConsolidationUpgrades(AccountArchive? after, int limit, CancellationToken cancellation);
    bool HasPendingOriginalConsolidationUpgrades(CancellationToken cancellation);
    IReadOnlyList<long> ReadUpgradeOriginals(OriginalConsolidationUpgrade upgrade, int limit, CancellationToken cancellation);
    UpgradeOriginalCandidate ReadUpgradeOriginal(AccountArchive scope, long blob, CancellationToken cancellation);
    bool AdvanceOriginalConsolidationUpgrade(OriginalConsolidationUpgrade upgrade, long through, IReadOnlyList<long> deferred);
    IReadOnlyList<long> ReadDeferredUpgradeOriginals(AccountArchive scope, long after, int limit, CancellationToken cancellation);
    void ClearDeferredUpgradeOriginals(AccountArchive scope, IReadOnlyList<long> completed);
    bool FinishOriginalConsolidationUpgrade(AccountArchive scope);
    OriginalConsolidationCommit ConsolidateVerifiedOriginal(AccountArchive scope, long blob, VerifiedOriginalPublication proof, int limit);
    OriginalConsolidationAudit BeginOriginalConsolidation(AccountArchive scope, long actor);
    void FinishOriginalConsolidation(OriginalConsolidationAudit audit, OriginalConsolidationOutcome outcome);
    ReaderOriginal? ReadReaderOriginal(AccountArchive scope, MediaRevisionId revision, ReaderAnchor? attachment = null,
        long? observation = null);
    byte[]? ReadReaderThumbnail(AccountArchive scope, MediaRevisionId revision, long applicationUser);
    MediaManifest? FindOriginalForRepair(AccountArchive scope, ReaderAnchor attachment, MediaRevisionId revision);
    bool RecordOriginalCheck(AccountArchive scope, MediaRevisionId revision, MediaManifest manifest,
        VerifiedDisplayMetadata? verified, bool originalMissing, OriginalContentIdentity? content = null);
    MediaChunk ReadReaderOriginalChunk(AccountArchive scope, MediaRevisionId revision, ReaderOriginal original, long offset);
    ReaderSearchResult SearchReader(AccountArchive scope, ReaderSearchQuery query, long? applicationUser = null, CancellationToken cancellation = default);
    void RebuildProjections(AccountArchive scope);
    ReaderPreferences ReadReaderPreferences(long workspace, long applicationUser);
    ReaderPreferences SaveReaderPreferences(long workspace, long applicationUser, ReaderPreferenceChange change);
    ArchiveCursor ReadArchiveCursor(long workspace);
    ArchiveReplay ReadArchiveReplay(long workspace, ArchiveCursor after, long applicationUser);
    void MaintainBrowserReplay(long workspace);
    void MaintainArchiveRetention(int coveragePerAccount, int coverageOverall);
    Guid? ReadTelegramRegistration(long workspace);
    bool TrySaveTelegramRegistration(long workspace, Guid? expected, Guid revision);
    IReadOnlyList<long> ReadTelegramWorkspaces();
    TelegramAccountSnapshot? ReadTelegramAccount(AccountArchive scope);
    void BeginArchiveErasure(AccountArchive scope, long actor, long revision, string confirmation);
    IReadOnlyList<MediaObjectKey> ReadArchiveErasureFiles(AccountArchive scope, int limit);
    void CompleteArchiveErasureFiles(AccountArchive scope, IReadOnlyList<MediaObjectKey> removed);
    (Guid? Registration, IReadOnlyList<TelegramAccountSnapshot> Accounts) ReadTelegramSetup(long workspace, long? applicationUser = null);
    TelegramAccountSnapshot CreateTelegramAccount(long workspace, string name);
    bool IsTelegramSessionCurrent(TelegramSessionOwner owner);
    TelegramAccountSnapshot? TrySaveTelegramAuthorization(
        TelegramAccountSnapshot expected, TelegramAccountAuthorization proposed, LiveCaptureAuthority? captureAuthority = null);
    TelegramHistoryClaim? TryClaimTelegramHistory(LiveCaptureAuthority authority);
    bool TryCommitTelegramHistory(TelegramHistoryClaim claim, TelegramHistoryPage page);
    void RetryTelegramHistory(TelegramHistoryClaim claim, DateTimeOffset retryAt, ArchiveJobCondition? condition = null);
    DetailRecoveryReport? ReadDetailRecovery(AccountArchive scope, long chat);
    DetailRecoveryReport QueueDetailRecovery(AccountArchive scope, long chat, DetailRecoverySelection selection);
    DetailRecoveryClaim? TryClaimDetailRecovery(LiveCaptureAuthority authority);
    bool TryCommitDetailRecovery(DetailRecoveryClaim claim, IReadOnlyList<MessageObservation> observations);
    void RetryDetailRecovery(DetailRecoveryClaim claim, DateTimeOffset retryAt, ArchiveJobCondition? condition = null);
    LiveCaptureAuthority? ReadTelegramDiscoveryAuthority(AccountArchive scope);
    TelegramCatalogPage ReadTelegramCatalog(AccountArchive scope, long after, string search);
    TelegramPolicyRevisions? TrySetTelegramSelection(AccountArchive scope, long expected, IReadOnlyList<TelegramSelectionEdit> edits);
    TelegramLivePlan? ReadTelegramLivePlan(AccountArchive scope);
    bool TryPublishTelegramDiscovery(LiveCaptureAuthority authority, IReadOnlyList<DiscoveredTelegramChat> chats,
        IReadOnlyList<DiscoveredTelegramFolder>? folders = null);
    bool TryPublishTelegramFolders(LiveCaptureAuthority authority, TelegramFolderPage page);
    IReadOnlyList<ArchiveJobView> ReadArchiveJobs(long workspace, long? account, long after);
    IReadOnlyList<ArchiveJobView> ReadArchiveJobs(long workspace, long applicationUser, ArchiveWorkQuery query);
    ArchiveWorkSnapshot ReadWorkSnapshot(long workspace, long applicationUser, ArchiveWorkQuery query);
    RetryArchiveJob RetryJob(long workspace, long job);
}

internal sealed record AdministratorCredentials(string PasswordHash, string RecoveryHashes);
internal sealed record LocalReaderCredentials(long ApplicationUser, string PasswordHash, long Revision);
