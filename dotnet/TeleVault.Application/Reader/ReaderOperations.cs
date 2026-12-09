using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Application;

internal sealed class ReaderOperations(IArchiveMetadata archive, IBinaryStore store, string version, string dataFolder,
    TimeProvider? clock = null, CaptureLiveness? captureLiveness = null, DownloadService? downloadService = null,
    MediaProcessingService? mediaProcessing = null)
{
    private readonly ArchiveQueryService _queries = new(archive);
    private static readonly TimeSpan StorageDetailsLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StatisticsLifetime = TimeSpan.FromMinutes(5);
    private readonly Lock _statisticsLock = new();
    private readonly Dictionary<(AccountArchive Scope, long? Chat), StatisticsCacheEntry> _statistics = [];
    private readonly Lock _storageDetailsLock = new();
    private readonly Dictionary<long, ArchiveStorageDetails> _storageDetails = [];

    internal ReaderDashboard Dashboard(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () =>
        {
            var accounts = archive.ReadDashboardAccounts(workspace, principal.ApplicationUser);
            lock (_statisticsLock)
            {
                var samples = _statistics.Where(item => item.Key.Scope.WorkspaceId == workspace)
                    .GroupBy(item => item.Key.Scope.AccountId)
                    .ToDictionary(group => group.Key, group => group.Max(item => item.Value.Sample.SampledAt));
                return new ReaderDashboard(accounts.Select(savedAccount =>
                {
                    var account = WithCaptureCheck(savedAccount);
                    if (mediaProcessing is not null)
                    {
                        try { account = account with { Processing = mediaProcessing.Read(principal, new(workspace, account.Id)) }; }
                        catch (KeyNotFoundException) { }
                    }
                    return samples.TryGetValue(account.Id, out var sampledAt) ? account with { LastStatisticsAt = sampledAt } : account;
                }).ToArray(), Now);
            }
        });

    private DashboardAccount WithCaptureCheck(DashboardAccount account)
    {
        var check = account.CaptureAuthority is { } authority ? captureLiveness?.Read(authority) : null;
        bool fresh = check is { Fresh: true };
        var status = account.Capture switch
        {
            DashboardCaptureState.Receiving or DashboardCaptureState.Backfilling when !fresh => DashboardCaptureState.Stale,
            DashboardCaptureState.Waiting when fresh => DashboardCaptureState.Receiving,
            _ => account.Capture,
        };
        var media = account.CaptureAuthority is { } active ? downloadService?.Read(active, account.Capture) : null;
        var retry = account.CaptureAuthority is { } retryAuthority && status is not (DashboardCaptureState.Paused or DashboardCaptureState.Off)
            ? captureLiveness?.ReadRetry(retryAuthority.Scope, retryAuthority.Generation) : null;
        return account with
        {
            Capture = status, LastCaptureCheckAt = check?.CheckedAt, Media = media, CaptureRetry = retry,
            LastSuccessfulContactAt = account.CaptureAuthority is { } contactAuthority
                ? captureLiveness?.ReadLastContact(contactAuthority.Scope, contactAuthority.Generation) : null,
            NeedsAttention = account.NeedsAttention || media is { Attention: > 0 } || status == DashboardCaptureState.Stale || retry is not null,
        };
    }

    internal ReaderSnapshot Snapshot(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadReaderSnapshot(workspace, principal.ApplicationUser));

    internal ReaderSnapshot Conversation(Principal principal, AccountArchive scope, long chat) =>
        AccessAdmission.InChat(principal, scope, chat,
            () => archive.ReadReaderSnapshot(scope.WorkspaceId, principal.ApplicationUser, (scope.AccountId, chat)));

    internal IReadOnlyList<ReaderAccount> Accounts(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadReaderAccounts(workspace, principal.ApplicationUser));

    internal ReaderRoster Roster(Principal principal, AccountArchive scope, ReaderRosterCursor? after, int? folder = null, bool archived = false) =>
        AccessAdmission.InVisibleAccount(principal, scope, () => archive.ReadReaderRoster(scope, principal.ApplicationUser, after, folder, archived));

    internal ReaderChatGroups ChatGroups(Principal principal, AccountArchive scope) =>
        AccessAdmission.InVisibleAccount(principal, scope, () => archive.ReadReaderChatGroups(scope, principal.ApplicationUser));

    internal ReaderPollHistory PollHistory(Principal principal, AccountArchive scope, ReaderAnchor anchor, ReaderPollCursor? after) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.ReadReaderPollHistory(scope, anchor, after));

    internal ReaderReactionHistory ReactionHistory(Principal principal, AccountArchive scope, ReaderAnchor anchor, ReaderReactionCursor? after) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.ReadReaderReactionHistory(scope, anchor, after));

    internal ReaderTranscriptPage Transcript(Principal principal, AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision, long? after) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.ReadTranscript(scope, anchor, revision, after));

    internal ReaderArchiveStatistics Statistics(Principal principal, AccountArchive scope, long? chat, bool refresh)
    {
        return chat is { } selected
            ? AccessAdmission.InChat(principal, scope, selected, Sample)
            : AccessAdmission.InVisibleAccount(principal, scope, Sample);

        ReaderArchiveStatistics Sample()
        {
            bool canViewStorage = CanSeeStorage(principal, scope.WorkspaceId);
            var key = (scope, chat);
            lock (_statisticsLock)
            {
                var now = Now;
                var saved = _statistics.GetValueOrDefault(key);
                var cached = !refresh && saved is not null && now >= saved.Sample.SampledAt && now - saved.Sample.SampledAt <= StatisticsLifetime
                    ? saved.Cursor : null;
                var (current, counts, cacheable) = archive.ReadReaderStatistics(scope, chat, cached, principal.ApplicationUser);
                if (counts is null)
                {
                    var renewed = saved ?? throw new InvalidOperationException("The archive reused an absent statistics sample.");
                    _statistics[key] = renewed with { Cursor = current };
                    return canViewStorage ? renewed.OwnerSample : renewed.Sample;
                }
                var sample = new ReaderArchiveStatistics(counts, Now);
                var ownerSample = sample with { CanViewStorage = true };
                if (cacheable)
                {
                    if (_statistics.Count >= 128 && !_statistics.ContainsKey(key))
                        _statistics.Remove(_statistics.MinBy(item => item.Value.Sample.SampledAt).Key);
                    _statistics[key] = new(current, sample, ownerSample);
                }
                return canViewStorage ? ownerSample : sample;
            }
        }
    }

    private sealed record StatisticsCacheEntry(ArchiveCursor Cursor, ReaderArchiveStatistics Sample, ReaderArchiveStatistics OwnerSample);

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    internal ReaderTelegramLinkTarget ResolveMessageLink(Principal principal, AccountArchive scope, TelegramMessageLink link, long? chat = null,
        int? topic = null)
    {
        ReaderTelegramLinkTarget Read() => archive.ResolveTelegramMessageLink(scope, link, chat, topic, principal.ApplicationUser);
        return chat is { } selected
            ? AccessAdmission.InChat(principal, scope, selected, Read)
            : AccessAdmission.InVisibleAccount(principal, scope, Read);
    }

    internal Guid CreateArchivedMessageLink(Principal principal, AccountArchive scope, ReaderAnchor anchor) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.GetOrCreateReaderMessageLink(scope, anchor));

    internal ReaderArchivedLinkTarget ResolveArchivedMessageLink(Principal principal, Guid handle) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
        {
            var target = archive.ResolveReaderMessageLink(principal.Workspace, principal.ApplicationUser, handle);
            return AccessAdmission.InChat(principal, new(principal.Workspace, target.Account), target.Chat, () => target);
        });

    internal ReaderEditPreview? PreviousEdit(Principal principal, AccountArchive scope, ReaderAnchor anchor, long current) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.ReadPreviousEdit(scope, anchor, current));

    internal ReaderEditedPage EditedMessages(Principal principal, AccountArchive scope, long chat, string? text, ReaderEditedCursor? after) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadEditedMessages(scope, chat, text, after, principal.ApplicationUser));

    internal ReaderDeletedPage DeletedMessages(Principal principal, AccountArchive scope, long chat, string? text, ReaderDeletedCursor? after) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadDeletedMessages(scope, chat, text, after, principal.ApplicationUser));

    internal ReaderHistoryCounts HistoryCounts(Principal principal, AccountArchive scope, long chat) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadHistoryCounts(scope, chat, principal.ApplicationUser));

    internal ReaderTimeline Timeline(Principal principal, AccountArchive scope, long chat, ReaderTimelineQuery query,
        ArchiveSourceId? source = null) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadReaderTimeline(scope, chat, query, principal.ApplicationUser, source));

    internal ReaderCalendar Calendar(Principal principal, AccountArchive scope, long chat, DateOnly month, TimeZoneInfo zone, int? topic = null) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadReaderCalendar(scope, chat, month, zone, topic, principal.ApplicationUser));

    internal ReaderCalendarJump CalendarAnchor(Principal principal, AccountArchive scope, long chat, DateOnly? day, TimeZoneInfo zone, int? topic = null) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.FindReaderCalendarAnchor(scope, chat, day, zone, topic, principal.ApplicationUser));

    internal ReaderSharedMedia Media(Principal principal, AccountArchive scope, long chat, long? after,
        ReaderMediaCategory? category = null, string? filter = null, int? topic = null) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadSharedMedia(scope, chat, after, category, filter, topic, principal.ApplicationUser));

    internal byte[] Thumbnail(Principal principal, AccountArchive scope, MediaRevisionId revision) =>
        AccessAdmission.InVisibleAccount(principal, scope, () => archive.ReadReaderThumbnail(scope, revision, principal.ApplicationUser)
            ?? throw new KeyNotFoundException());

    internal ReaderPinPage Pins(Principal principal, AccountArchive scope, long chat, bool current, long? before, int? topic = null) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadPins(scope, chat, current, before, topic));

    internal ReaderForum Forum(Principal principal, AccountArchive scope, long chat) =>
        AccessAdmission.InChat(principal, scope, chat, () => archive.ReadForum(scope, chat));

    internal ReaderPeerInfo PeerInformation(Principal principal, AccountArchive scope, long chat, long? message, int? topic,
        CancellationToken cancellation = default) => _queries.PeerInformation(principal, scope, chat, message, topic, cancellation);

    internal ReaderGroupProfiles GroupProfiles(Principal principal, AccountArchive scope, long chat, long? after,
        CancellationToken cancellation = default) => _queries.GroupProfiles(principal, scope, chat, after, cancellation);

    internal ReaderGroupProfileProgress GroupProfileProgress(Principal principal, AccountArchive scope, long chat,
        CancellationToken cancellation = default) => _queries.GroupProfileProgress(principal, scope, chat, cancellation);

    internal ReaderGroupProfileHistory GroupProfileHistory(Principal principal, AccountArchive scope, long chat, long user,
        long? before, CancellationToken cancellation = default) =>
        _queries.GroupProfileHistory(principal, scope, chat, user, before, cancellation);

    internal ReaderProfilePhotos ProfilePhotos(Principal principal, AccountArchive scope, long chat, long? message, long? before,
        long? snapshot = null) => AccessAdmission.InChat(principal, scope, chat,
            () => archive.ReadPeerPhotos(scope, chat, message, before, snapshot, principal.ApplicationUser));

    internal ReaderMessageInformation MessageInformation(Principal principal, AccountArchive scope, ReaderAnchor anchor,
        CancellationToken cancellation = default)
    {
        var result = _queries.MessageInformation(principal, scope, anchor, cancellation);
        if (result.CompressedCopies is not { Count: > 0 })
            return result;
        try
        {
            return AccessAdmission.InAccount(principal, scope, () => result with { CanSaveCompressedCopy = true },
                WorkspaceRole.Operator);
        }
        catch (KeyNotFoundException)
        {
            return result;
        }
    }

    internal byte[] CompressedCopy(Principal principal, AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision,
        CancellationToken cancellation) => _queries.CompressedCopy(principal, scope, anchor, revision, cancellation);

    internal ReaderHistory History(Principal principal, AccountArchive scope, ReaderAnchor anchor, long? after, long? around = null) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.ReadReaderHistory(principal, scope, anchor, after, around));

    internal ReaderHistory Retained(Principal principal, AccountArchive scope, ReaderAnchor anchor, long? observation) =>
        AccessAdmission.InChat(principal, scope, anchor.Chat, () => archive.ReadRetainedObservation(scope, anchor, observation));

    internal ReaderSearchResult Search(Principal principal, AccountArchive scope, ReaderSearchQuery query,
        CancellationToken cancellation = default) => _queries.Search(principal, scope, query, cancellation);

    internal ReaderChangePage Changes(Principal principal, AccountArchive scope, ReaderChangeQuery query)
    {
        ReaderChangePage Read() => archive.ReadChanges(scope, principal.ApplicationUser, query, Now);
        return query.Chat is { } chat
            ? AccessAdmission.InChat(principal, scope, chat, Read)
            : AccessAdmission.InVisibleAccount(principal, scope, Read);
    }

    internal void SaveChangeFilters(Principal principal, AccountArchive scope, ReaderChangeFilters filters) =>
        AccessAdmission.InVisibleAccount(principal, scope, () => { archive.SaveChangeFilters(scope, principal.ApplicationUser, filters); return true; });

    internal void MarkChangesSeen(Principal principal, AccountArchive scope, long throughCommit) =>
        AccessAdmission.InVisibleAccount(principal, scope, () => { archive.MarkChangesSeen(scope, principal.ApplicationUser, throughCommit); return true; });

    internal ReaderWallpaper ReadWallpaper(Principal principal) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () => archive.ReadWallpaper(principal.Workspace, principal.ApplicationUser));

    internal void SetWallpaper(Principal principal, ReaderWallpaper value) => AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
    {
        value.Validate();
        archive.WriteWallpaper(principal.Workspace, principal.ApplicationUser, value);
        return true;
    });

    internal ReaderNotificationPreference ReadNotifications(Principal principal) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () => new ReaderNotificationPreference(
            archive.ReadNotifications(principal.Workspace, principal.ApplicationUser)));

    internal void SetNotifications(Principal principal, ReaderNotificationPreference value) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
        {
            archive.WriteNotifications(principal.Workspace, principal.ApplicationUser, value.Enabled);
            return true;
        });

    internal ReaderStatisticsPreference ReadStatisticsPreference(Principal principal) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
            archive.ReadStatisticsPreference(principal.Workspace, principal.ApplicationUser));

    internal void SetStatisticsPreference(Principal principal, ReaderStatisticsPreferenceChange value) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
        {
            value.Validate();
            archive.WriteStatisticsPreference(principal.Workspace, principal.ApplicationUser, value);
            return true;
        });

    internal ReaderPreferences ReadPreferences(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadReaderPreferences(workspace, principal.ApplicationUser));

    internal ReaderPreferences SavePreferences(Principal principal, long workspace, ReaderPreferenceChange change)
    {
        ReaderPreferences Save() => archive.SaveReaderPreferences(workspace, principal.ApplicationUser, change);
        if (change is not ReaderPreferenceChange.Location location)
            return AccessAdmission.InWorkspace(principal, workspace, Save);
        var scope = new AccountArchive(workspace, location.Account);
        return location.Chat is { } chat
            ? AccessAdmission.InChat(principal, scope, chat, Save)
            : AccessAdmission.InVisibleAccount(principal, scope, Save);
    }

    internal ReaderStorage Storage(Principal principal, long workspace, bool details = false)
    {
        AccessAdmission.InWorkspace(principal, workspace, () => true);
        long? free;
        try { free = store.AvailableBytes; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { free = null; }
        return AccessAdmission.InWorkspace(principal, workspace, () =>
        {
            var now = Now;
            var sample = new ReaderStorage(null, free, free is < ArchiveStorageFacts.VolumeReserve, version, Environment.WorkingSet, now);
            if (!details || !CanSeeStorage(principal, workspace)) return sample;
            var sizes = ReadStorageDetails(workspace);
            return sample with { Folder = dataFolder, DatabaseBytes = sizes.DatabaseBytes, VerifiedMediaBytes = sizes.VerifiedMediaBytes,
                DetailsSampledAt = sizes.SampledAt };
        });
    }

    private ArchiveStorageDetails ReadStorageDetails(long workspace)
    {
        lock (_storageDetailsLock)
        {
            var now = Now;
            if (_storageDetails.TryGetValue(workspace, out var cached) && now >= cached.SampledAt && now - cached.SampledAt < StorageDetailsLifetime)
                return cached;
            var sample = new ArchiveStorageDetails(DatabaseFileBytes(), archive.ReadVerifiedMediaBytes(workspace), now);
            _storageDetails[workspace] = sample;
            return sample;
        }
    }

    private sealed record ArchiveStorageDetails(long? DatabaseBytes, long VerifiedMediaBytes, DateTimeOffset SampledAt);

    private static bool CanSeeStorage(Principal principal, long workspace)
    {
        try { return AccessAdmission.InWorkspace(principal, workspace, () => true, WorkspaceRole.Owner); }
        catch (KeyNotFoundException) { return false; }
    }

    private long? DatabaseFileBytes()
    {
        string path = Path.Combine(dataFolder, "database", "archive.sqlite3");
        try
        {
            long bytes = new FileInfo(path).Length;
            var wal = new FileInfo(path + "-wal");
            return bytes + (wal.Exists ? wal.Length : 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal SqliteRuntime ReadRuntime(Principal principal, long workspace) =>
        AccessAdmission.InWorkspace(principal, workspace, archive.ReadRuntime, WorkspaceRole.Owner);

    internal ArchiveReplay ReplayAfter(Principal principal, long workspace, ArchiveCursor cursor) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadArchiveReplay(workspace, cursor, principal.ApplicationUser));
}

internal sealed record ReaderStorage(string? Folder, long? FreeBytes, bool LowSpace, string Version, long ProcessBytes,
    DateTimeOffset SampledAt, long? DatabaseBytes = null, long? VerifiedMediaBytes = null, DateTimeOffset? DetailsSampledAt = null);
