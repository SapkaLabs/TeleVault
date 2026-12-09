using System.Text;
using System.Text.Json;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int TimelineSize = 48;
    private const int TimelineAlbumEdgeSize = 20;
    private const int RosterSize = 50;
    private const int HistorySize = 32;

    public long ReadVerifiedMediaBytes(long workspace) => _database.Read(db => db.InWorkspace<MediaAcquisition>(new(workspace))
        .Where(row => row.Phase == MediaRecoveryPhase.Available && !row.Damaged)
        .Select(row => new { row.AccountId, row.BlobId, row.Received }).Distinct().Sum(row => row.Received));

    public IReadOnlyList<ReaderAccount> ReadReaderAccounts(long workspace, long applicationUser) => _database.Read(db =>
        VisibleAccounts(db, WorkspaceKey(workspace), new(applicationUser)).OrderBy(row => row.SortName).ThenBy(row => row.AccountId)
            .Select(row => new { row.AccountId, row.Name }).AsEnumerable()
            .Select(row => new ReaderAccount(row.AccountId.Value, row.Name)).ToArray());

    public IReadOnlyList<DashboardAccount> ReadDashboardAccounts(long workspace, long applicationUser) => _database.ReadSnapshot(db =>
    {
        var key = WorkspaceKey(workspace);
        var user = new ApplicationUserId(applicationUser);
        var grants = AccountGrants(db, key, user);
        var peers = db.InWorkspace<Peer>(key).Where(row => row.Selected);
        var jobs = db.InWorkspace<ArchiveJob>(key);
        var checkpoints = db.InWorkspace<SourceCheckpoint>(key);
        var captures = db.InWorkspace<CaptureBatch>(key);
        var observations = db.InWorkspace<MessageObservationRow>(key);

        return db.InWorkspace<TelegramAccount>(key).Where(account => grants.Any(grant => grant.AccountId == account.AccountId))
            .OrderBy(account => account.SortName).ThenBy(account => account.AccountId)
            .Select(account => new
            {
                account.AccountId, account.Name, account.Session.Phase, account.Control.Generation,
                ControlRevision = account.Control.Revision, account.Control.PolicyRevision,
                account.Control.HasKnownCaptureGap,
                Selected = peers.Count(peer => peer.AccountId == account.AccountId),
                Connection = checkpoints.Where(checkpoint => checkpoint.AccountId == account.AccountId &&
                    checkpoint.Generation == account.Control.Generation)
                    .Select(checkpoint => (CaptureConnection?)checkpoint.Connection).FirstOrDefault(),
                Attention = jobs.Any(job => job.AccountId == account.AccountId && job.Kind != ArchiveJobKind.Media &&
                    job.Status == ArchiveJobStatus.NeedsAttention),
                Backfill = jobs.Where(job => job.AccountId == account.AccountId && job.Kind == ArchiveJobKind.Backfill &&
                    job.Status == ArchiveJobStatus.Running && job.Peer.Selected)
                    .OrderByDescending(job => job.Id).Select(job => (long?)job.Progress).FirstOrDefault(),
                // Scalar lookups reach the last observation using the account key.
                LastCaptureAt = captures.Where(batch => batch.AccountId == account.AccountId).OrderByDescending(batch => batch.Id)
                    .Select(batch => (long?)batch.ObservedAt).FirstOrDefault(),
                LastCaptureOrigin = captures.Where(batch => batch.AccountId == account.AccountId).OrderByDescending(batch => batch.Id)
                    .Select(batch => (ReaderProvenance?)batch.Origin).FirstOrDefault(),
                LastCommittedChangeAt = observations.Where(observation => observation.AccountId == account.AccountId)
                    .OrderByDescending(observation => observation.Id).Select(observation => (long?)observation.Batch.ObservedAt).FirstOrDefault(),
                LastCaptureCoverage = account.Control.CoverageBatchId.HasValue &&
                    account.Control.CoverageBatchId == captures.Where(batch => batch.AccountId == account.AccountId)
                        .OrderByDescending(batch => batch.Id).Select(batch => (CaptureBatchId?)batch.Id).FirstOrDefault()
                    ? account.Control.BatchCoverage : null,
            }).AsEnumerable().Select(account =>
            {
                var (connection, capture) = DashboardStatus(TelegramAuthorizationJson.ReadPhase(account.Phase),
                    account.Selected, account.Connection, account.Backfill.HasValue);
                return new DashboardAccount(account.AccountId.Value, account.Name, connection, capture, account.Selected,
                    account.Attention || connection is DashboardConnection.Interrupted or DashboardConnection.Revoking ||
                    capture == DashboardCaptureState.Interrupted,
                    capture == DashboardCaptureState.Backfilling ? account.Backfill : null,
                    account.LastCaptureAt is { } observed ? DateTimeOffset.FromUnixTimeSeconds(observed) : null,
                    account.LastCaptureOrigin,
                    LastCaptureCoverage: account.LastCaptureCoverage,
                    CaptureAuthority: new(new AccountArchive(workspace, account.AccountId.Value), account.Generation.Value,
                        account.PolicyRevision.Value, account.ControlRevision.Value),
                    LastCommittedChangeAt: account.LastCommittedChangeAt is { } changed ? DateTimeOffset.FromUnixTimeSeconds(changed) : null,
                    HasKnownCaptureGap: account.HasKnownCaptureGap, CaptureWorkNeedsReview: account.Attention);
            }).ToArray();
    });

    public long DownloadRevision => _database.DownloadCommitRevision;

    public IReadOnlyDictionary<long, DashboardMediaWork> ReadDownloadWork(long workspace, int maximumAccounts = 256) => _database.ReadSnapshot(db =>
    {
        var key = WorkspaceKey(workspace);
        var accounts = db.InWorkspace<TelegramAccount>(key).OrderBy(row => row.AccountId)
            .Take(maximumAccounts).Select(row => row.AccountId).ToArray();
        var jobs = db.InWorkspace<ArchiveJob>(key).Where(job => job.Kind == ArchiveJobKind.Media && accounts.Contains(job.AccountId));
        var verified = db.InWorkspace<MediaAcquisition>(key).Where(row => accounts.Contains(row.AccountId) &&
                row.Phase == MediaRecoveryPhase.Available && !row.Damaged)
            .GroupBy(row => row.AccountId).Select(rows => new { Account = rows.Key, Count = rows.Count() })
            .ToDictionary(row => row.Account, row => row.Count);
        var work = BuildDownloadWork(jobs, Now);
        return accounts.ToDictionary(account => account.Value, account =>
            (work.GetValueOrDefault(account) ?? DashboardMediaWork.Empty) with { Verified = verified.GetValueOrDefault(account) });
    });

    private static IReadOnlyDictionary<TelegramAccountId, DashboardMediaWork> BuildDownloadWork(IQueryable<ArchiveJob> mediaJobs, long now)
    {
        var mediaWork = mediaJobs
            .GroupBy(job => job.AccountId).Select(items => new
            {
                Account = items.Key,
                Queued = items.Count(job => job.Status == ArchiveJobStatus.Ready || job.Status == ArchiveJobStatus.Waiting ||
                    job.Status == ArchiveJobStatus.RetryScheduled || job.Status == ArchiveJobStatus.Paused),
                Running = items.Count(job => job.Status == ArchiveJobStatus.Running),
                Unavailable = items.Count(job => job.Status == ArchiveJobStatus.SourceUnavailable),
                Attention = items.Count(job => job.Status == ArchiveJobStatus.NeedsAttention),
                TelegramWait = items.Where(job => job.Status == ArchiveJobStatus.Waiting &&
                    job.Condition == ArchiveJobCondition.Telegram && job.EligibleAt > now)
                    .Max(job => (long?)job.EligibleAt),
            }).AsEnumerable().ToDictionary(row => row.Account);
        var schedule = ScheduledMediaJobs(mediaJobs).GroupBy(job => job.AccountId).Select(items => new
        {
            Account = items.Key,
            Ready = items.Any(job => job.Status == ArchiveJobStatus.Ready || job.EligibleAt <= now),
            Retry = items.Where(job => job.Status != ArchiveJobStatus.Ready && job.EligibleAt > now)
                .Min(job => (long?)job.EligibleAt),
        }).AsEnumerable().ToDictionary(row => row.Account);
        var inProgress = mediaJobs.Where(job => job.Peer.Selected && job.Media != null && job.Media.Acquisition != null &&
                !job.Media.Acquisition.Damaged && job.Media.Acquisition.Phase != MediaRecoveryPhase.Available &&
                (job.Status == ArchiveJobStatus.Running || job.Status == ArchiveJobStatus.Ready &&
                    (job.Media.Acquisition.Received > 0 || job.Media.Acquisition.Phase != MediaRecoveryPhase.Receiving)))
            .GroupBy(job => new { job.AccountId, job.Status, Receiving = job.Media!.Acquisition!.Phase == MediaRecoveryPhase.Receiving })
            .Select(items => new
            {
                items.Key.AccountId, items.Key.Status, items.Key.Receiving,
                Files = items.Count(),
                Received = items.Sum(job => job.Media!.Acquisition!.Received),
                Expected = items.Sum(job => job.Media!.Length),
                Unknown = items.Count(job => job.Media!.Length == null),
            }).AsEnumerable().ToLookup(row => row.AccountId);

        return mediaWork.ToDictionary(entry => entry.Key, entry =>
        {
            var counts = entry.Value;
            var scheduled = schedule.GetValueOrDefault(entry.Key);
            long? retry = counts.TelegramWait ?? (scheduled is { Ready: false } ? scheduled.Retry : null);
            // A completed turn releases its claim before the next turn can resume the same original.
            var current = inProgress[entry.Key].Where(row => retry is null || row.Status == ArchiveJobStatus.Running).ToArray();
            var receiving = current.Where(row => row.Receiving).ToArray();
            var activity = receiving.Length switch
            {
                > 0 => new DashboardMediaActivity(DashboardMediaPhase.Receiving,
                    receiving.Sum(row => row.Received), receiving.All(row => row.Unknown == 0)
                        ? receiving.Sum(row => row.Expected) : null, ReceivingFiles: receiving.Sum(row => row.Files)),
                _ when current.Length != 0 => new DashboardMediaActivity(DashboardMediaPhase.Verifying),
                _ when retry is { } deadline => new DashboardMediaActivity(DashboardMediaPhase.RetryWait,
                    RetryAt: DateTimeOffset.FromUnixTimeSeconds(deadline)),
                _ when counts.Queued > 0 => new DashboardMediaActivity(DashboardMediaPhase.Queued),
                _ => new DashboardMediaActivity(DashboardMediaPhase.Idle)
            };
            return new DashboardMediaWork(counts.Queued, counts.Running, 0,
                counts.Unavailable, counts.Attention, Activity: activity);
        });
    }

    private static (DashboardConnection, DashboardCaptureState) DashboardStatus(TelegramAccountPhase phase,
        int selected, CaptureConnection? connection, bool backfill) => phase switch
    {
        TelegramAccountPhase.Disconnected => (DashboardConnection.Disconnected, DashboardCaptureState.Off),
        TelegramAccountPhase.Revoking => (DashboardConnection.Revoking, DashboardCaptureState.Off),
        TelegramAccountPhase.Interrupted => (DashboardConnection.Interrupted, DashboardCaptureState.Interrupted),
        TelegramAccountPhase.Connected { Paused: true } => (DashboardConnection.Connected, DashboardCaptureState.Paused),
        TelegramAccountPhase.Connected when selected == 0 => (DashboardConnection.Connected, DashboardCaptureState.Off),
        TelegramAccountPhase.Connected when connection == CaptureConnection.Interrupted =>
            (DashboardConnection.Connected, DashboardCaptureState.Interrupted),
        TelegramAccountPhase.Connected when backfill => (DashboardConnection.Connected, DashboardCaptureState.Backfilling),
        TelegramAccountPhase.Connected when connection == CaptureConnection.Receiving =>
            (DashboardConnection.Connected, DashboardCaptureState.Receiving),
        TelegramAccountPhase.Connected => (DashboardConnection.Connected, DashboardCaptureState.Waiting),
        _ => (DashboardConnection.SigningIn, DashboardCaptureState.Off),
    };

    private static IQueryable<TelegramAccount> VisibleAccounts(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user)
    {
        var grants = AccountGrants(db, workspace, user);
        var chats = ChatGrants(db, workspace, user);
        return db.InWorkspace<TelegramAccount>(workspace).Where(account =>
            grants.Any(row => row.AccountId == account.AccountId) || chats.Any(row => row.AccountId == account.AccountId));
    }

    private static IQueryable<TelegramAccountGrant> LocalGrants(ArchiveDbContext db, WorkspaceId workspace) =>
        AccountGrants(db, workspace, ArchiveDbContext.LocalUser);

    private static IQueryable<TelegramAccountGrant> AccountGrants(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<TelegramAccountGrant>(workspace).Where(row => row.UserId == user);

    private static IQueryable<TelegramChatGrant> ChatGrants(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<TelegramChatGrant>(workspace).Where(row => row.UserId == user);

    private static long? SelectedChatsUser(ArchiveDbContext db, AccountArchive scope, long? applicationUser)
    {
        var account = new TelegramAccountId(scope.AccountId);
        return applicationUser is { } user && !AccountGrants(db, new(scope.WorkspaceId), new(user))
            .Any(row => row.AccountId == account) ? user : null;
    }

    private static IQueryable<Peer> VisiblePeers(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user, IQueryable<Peer> peers)
    {
        var accounts = AccountGrants(db, workspace, user);
        var chats = ChatGrants(db, workspace, user);
        return peers.Where(peer => accounts.Any(grant => grant.AccountId == peer.AccountId) ||
            chats.Any(grant => grant.AccountId == peer.AccountId && grant.PeerId == peer.Id));
    }

    public ReaderSnapshot ReadReaderSnapshot(long workspace, long applicationUser, (long Account, long Chat)? conversation = null) =>
        _database.Read(db =>
        {
            var key = WorkspaceKey(workspace);
            var user = new ApplicationUserId(applicationUser);
            var accounts = db.InWorkspace<TelegramAccount>(key);
            var permittedPeers = VisiblePeers(db, key, user, db.InWorkspace<Peer>(key));
            var current = db.InWorkspace<CurrentConversation>(key);
            var peers = permittedPeers.Where(peer => peer.Selected ||
                current.Any(row => row.AccountId == peer.AccountId && row.PeerId == peer.Id));
            var roster = (from peer in peers
                          join account in accounts on peer.AccountId equals account.AccountId
                          orderby peer.SortName, peer.AccountId, peer.Id
                          select new { peer, account.Name, account.Policy.Desired, account.Policy.Applied })
                .Take(200).AsEnumerable().Select(row => ChatSummary(row.peer, row.Name, row.Desired, row.Applied)).ToArray();
            var cursor = Cursor(db, key);
            if (conversation is not { } selected)
                return new ReaderSnapshot(roster, [], null, cursor);
            var scope = new AccountArchive(workspace, selected.Account);
            var selectedAccount = new TelegramAccountId(selected.Account);
            var chat = new PeerId(selected.Chat);
            var permitted = permittedPeers.Where(row => row.AccountId == selectedAccount);
            if (!permitted.Any(row => row.Id == chat))
                throw MissingTarget();
            RequireChat(db, scope, selected.Chat);
            var route = ReadRoute(db, scope, selected.Chat, permitted);
            var rows = Conversation(db, route).OrderByDescending(row => row.PeerId != route.First)
                .ThenByDescending(row => row.SourceId).Take(100)
                .Select(row => new { row.PeerId, row.ObservationId, row.Observation.Body, row.Observation.Deleted })
                .AsEnumerable().Select(row => new ReaderSnapshotMessage(-row.ObservationId.Value,
                    row.Deleted ? "Deleted in Telegram" : row.Body ?? "", route.Other.HasValue ? row.PeerId.Value : null))
                .Reverse().ToArray();
            return new ReaderSnapshot(roster, rows, route.Migration, cursor);
        });

    public ReaderRoster ReadReaderRoster(AccountArchive scope, long applicationUser, ReaderRosterCursor? after, int? folder = null, bool archived = false)
    {
        if (after is { Time: < 0 } or { Chat: <= 0 } || folder is <= 0 || folder.HasValue && archived)
            throw new ArgumentException("Invalid roster cursor.");
        return _database.Read(db =>
        {
            var account = RequireReaderAccount(db, scope);
            var policy = Policy(db, scope);
            var current = db.InAccount<CurrentConversation>(scope);
            var present = current.Where(row => !row.Observation.Deleted);
            var peers = VisiblePeers(db, WorkspaceKey(scope.WorkspaceId), new(applicationUser), ReaderPeers(db, scope));
            var members = db.InAccount<TelegramChatFolderMember>(scope);
            peers = folder is { } id
                ? peers.Where(peer => members.Any(member => member.FolderId == id && member.PeerId == peer.Id))
                : archived ? peers.Where(peer => peer.TelegramArchived == true) : peers.Where(peer => peer.TelegramArchived != true);
            var visible = peers
                .Select(peer => new
                {
                    Peer = peer,
                    Latest = present.Where(row => row.PeerId == peer.Id).OrderByDescending(row => row.SourceId)
                        .Select(row => (ObservationId?)row.ObservationId).FirstOrDefault(),
                    Time = present.Where(row => row.PeerId == peer.Id).OrderByDescending(row => row.SourceId)
                        .Select(row => row.SentAt).FirstOrDefault(),
                });
            if (after is { } boundary)
            {
                var peerId = new PeerId(boundary.Chat);
                visible = visible.Where(row => (row.Time ?? 0) < boundary.Time ||
                    (row.Time ?? 0) == boundary.Time && row.Peer.Id < peerId);
            }
            var observations = db.InAccount<MessageObservationRow>(scope);
            var media = ReaderAttachments(db, scope);
            var page = visible.OrderByDescending(row => row.Time ?? 0).ThenByDescending(row => row.Peer.Id).Take(RosterSize + 1);
            var rows = (from row in page
                        join observed in observations on row.Latest equals (ObservationId?)observed.Id into latest
                        from observed in latest.DefaultIfEmpty()
                        select new
                        {
                            row.Peer.Id, row.Peer.Name, row.Peer.Selected, row.Peer.Kind, row.Time,
                            row.Peer.TelegramUsername, row.Peer.TelegramParticipants,
                            observed.Body, observed.TextEntities, observed.Outgoing, observed.SenderDisplay, observed.Detail,
                            MediaType = media.Where(item => (ObservationId?)item.ObservationId == row.Latest)
                                .OrderBy(item => item.Position).Select(item => (CapturedMediaKind?)item.Kind).FirstOrDefault(),
                            DisplayKind = media.Where(item => (ObservationId?)item.ObservationId == row.Latest)
                                .OrderBy(item => item.Position).Select(item => item.DisplayKind).FirstOrDefault(),
                        }).AsEnumerable().Select(row =>
            {
                var kind = (ReaderPeerKind)row.Kind;
                var preview = ChatPreview(ArchivedTextPreview.Conceal(row.Body, row.TextEntities), row.Outgoing, row.SenderDisplay, row.MediaType,
                    row.DisplayKind, kind, row.Detail) ?? ChatRosterFallback(kind, row.TelegramUsername, row.TelegramParticipants);
                return new ReaderRosterChat(scope.AccountId, account.Name, row.Id.Value, row.Name, row.Selected,
                    policy.Desired.Value, policy.Applied.Value, kind, preview, row.Time);
            }).ToList();
            var tail = rows.Count > RosterSize ? rows[RosterSize - 1] : null;
            return new ReaderRoster(rows.Take(RosterSize).ToArray(), tail is null ? null : new(tail.SourceTime ?? 0, tail.Chat));
        });
    }

    private static IQueryable<Peer> ReaderPeers(ArchiveDbContext db, AccountArchive scope)
    {
        var current = db.InAccount<CurrentConversation>(scope);
        return db.InAccount<Peer>(scope).Where(peer => peer.Selected || current.Any(row => row.PeerId == peer.Id));
    }

    public ReaderChatGroups ReadReaderChatGroups(AccountArchive scope, long applicationUser) => _database.Read(db =>
    {
        RequireReaderAccount(db, scope);
        var workspace = WorkspaceKey(scope.WorkspaceId);
        var user = new ApplicationUserId(applicationUser);
        var account = new TelegramAccountId(scope.AccountId);
        bool wholeAccount = AccountGrants(db, workspace, user).Any(grant => grant.AccountId == account);
        var peers = VisiblePeers(db, workspace, user, ReaderPeers(db, scope));
        var members = db.InAccount<TelegramChatFolderMember>(scope);
        var folders = db.InAccount<TelegramChatFolder>(scope).OrderBy(row => row.Position)
            .Select(folder => new
            {
                folder.Id, folder.Name, folder.Emoji,
                ChatCount = members.Count(member => member.FolderId == folder.Id && peers.Any(peer => peer.Id == member.PeerId)),
            })
            .Where(folder => wholeAccount || folder.ChatCount != 0)
            .Select(folder => new ReaderFolder(folder.Id, folder.Name, folder.Emoji, folder.ChatCount)).ToArray();
        return new ReaderChatGroups(folders, peers.Count(peer => peer.TelegramArchived == true));
    });

    public ReaderArchiveCounts ReadReaderArchiveCounts(AccountArchive scope, long? chat, int? topic = null) =>
        _database.Read(db => ReadArchiveCounts(db, scope, chat, topic));

    public (ArchiveCursor Cursor, ReaderArchiveCounts? Counts, bool Cacheable) ReadReaderStatistics(
        AccountArchive scope, long? chat, ArchiveCursor? cached, long applicationUser) =>
        _database.Read<(ArchiveCursor, ReaderArchiveCounts?, bool)>(db =>
        {
            var workspace = WorkspaceKey(scope.WorkspaceId);
            var stream = Stream(db, workspace);
            var current = Cursor(stream);
            long? selectedChatsUser = SelectedChatsUser(db, scope, applicationUser);
            if (selectedChatsUser is null && cached is { } previous && previous.Archive == current.Archive && previous.Workspace == current.Workspace &&
                previous.Epoch == current.Epoch && previous.Sequence >= stream.Floor.Value && previous.Sequence <= current.Sequence)
            {
                var after = new BrowserSequence(previous.Sequence);
                var account = new TelegramAccountId(scope.AccountId);
                if (previous.Sequence == current.Sequence || !db.InWorkspace<BrowserNotification>(workspace).Any(row =>
                    row.Id > after && row.Resource != ArchiveResource.Work && (row.AccountId == null || row.AccountId == account)))
                    return (current, null, true);
            }
            return (current, ReadArchiveCounts(db, scope, chat, null, permitted: PermittedPeers(db, scope, selectedChatsUser)),
                selectedChatsUser is null);
        });

    private static ReaderArchiveCounts ReadArchiveCounts(ArchiveDbContext db, AccountArchive scope, long? chat, int? topic,
        PeerId? related = null, IQueryable<Peer>? permitted = null)
    {
        RequireReaderAccount(db, scope);
        var peers = ReaderPeers(db, scope);
        var messages = db.InAccount<CurrentConversation>(scope);
        if (permitted is not null)
        {
            peers = peers.Where(row => permitted.Any(peer => peer.Id == row.Id));
            messages = messages.Where(row => permitted.Any(peer => peer.Id == row.PeerId));
        }
        var media = ReaderAttachments(db, scope).Where(row => peers.Any(peer => peer.Id == row.Observation.Message.PeerId));
        if (chat is { } key)
        {
            RequireChat(db, scope, key);
            var peer = new PeerId(key);
            var other = topic is null ? related ?? peer : peer;
            peers = peers.Where(row => row.Id == peer || row.Id == other);
            messages = messages.Where(row => row.PeerId == peer || row.PeerId == other);
            media = media.Where(row => row.Observation.Message.PeerId == peer || row.Observation.Message.PeerId == other);
            if (topic is { } selected)
            {
                messages = InTopic(messages, key, selected);
                media = media.Where(row => (row.Observation.TopicId ?? row.Observation.Message.Current!.TopicId ??
                    CapturedForumTopic.GeneralId) == selected);
            }
        }
        var messageTotals = messages.GroupBy(_ => 1).Select(rows => new
        {
            Count = rows.LongCount(),
            Oldest = rows.Min(row => row.SentAt),
        }).FirstOrDefault();
        var mediaTotals = media.GroupBy(_ => 1).Select(rows => new
        {
            Count = rows.LongCount(),
            Verified = rows.LongCount(row => row.Acquisition != null && row.Acquisition.Phase == MediaRecoveryPhase.Available && !row.Acquisition.Damaged),
            Bytes = rows.Sum(row => row.Acquisition != null && row.Acquisition.Phase == MediaRecoveryPhase.Available &&
                !row.Acquisition.Damaged ? row.Acquisition.Received : 0),
        }).FirstOrDefault();
        return new ReaderArchiveCounts(peers.LongCount(), messageTotals?.Count ?? 0, mediaTotals?.Count ?? 0,
            mediaTotals?.Verified ?? 0, mediaTotals?.Bytes ?? 0, messageTotals?.Oldest);
    }

    public ReaderTelegramLinkTarget ResolveTelegramMessageLink(AccountArchive scope, TelegramMessageLink link, long? chat = null, int? topic = null,
        long? applicationUser = null) => _database.Read(db =>
    {
        if (chat is <= 0 || topic.HasValue && chat is null)
            throw new ArgumentException("Invalid Telegram link scope.");
        IQueryable<PeerId> peers = link switch
        {
            TelegramMessageLink.Public target => db.InAccount<TelegramPeerAlias>(scope)
                .Where(row => row.Name == target.Alias).Select(row => row.PeerId),
            TelegramMessageLink.Channel target => db.InAccount<Peer>(scope)
                .Where(row => row.Kind == TelegramPeerKind.Channel && row.SourceId == new SourcePeerId(target.TelegramId))
                .Select(row => row.Id),
            _ => throw new ArgumentException("Unsupported Telegram link."),
        };
        var permitted = PermittedPeers(db, scope, applicationUser);
        if (permitted is not null)
            peers = peers.Where(id => permitted.Any(peer => peer.Id == id));
        var matches = peers.Distinct().Take(2).ToArray();
        if (matches.Length != 1 || chat.HasValue && matches[0].Value != chat)
            throw MissingTarget();
        var message = new SourceMessageId(link.Message);
        var peer = matches[0];
        int? selected = ResolveTopic(db, scope, peer.Value, topic);
        var candidates = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer && row.SourceId == message);
        var match = InTopic(candidates, peer.Value, selected).Select(row => new { row.TopicId }).SingleOrDefault();
        if (match is null)
            throw MissingTarget();
        int? resolved = match.TopicId ?? selected ?? ResolveTopic(db, scope, peer.Value, CapturedForumTopic.GeneralId);
        if (link.Thread is { } thread && resolved != thread)
            throw MissingTarget();
        return new ReaderTelegramLinkTarget(peer.Value, link.Message, resolved);
    });

    private static string? ChatPreview(string? body, bool? outgoing, string? sender, CapturedMediaKind? media,
        ArchivedMediaKind? displayKind, ReaderPeerKind kind, string? detail)
    {
        var text = !string.IsNullOrWhiteSpace(body) ? body
            : ArchivedDetailJson.Read(detail) switch
            {
                ArchivedMessageDetail.Poll poll => poll.Question ?? "Poll",
                ArchivedMessageDetail.Location location => location.Venue ?? "Location",
                ArchivedMessageDetail.Contact => "Contact",
                ArchivedMessageDetail.WebPreview page => page.Title ?? page.Site ?? "Link preview",
                _ => displayKind switch
                {
                    ArchivedMediaKind.Photo => "Photo",
                    ArchivedMediaKind.Video => "Video",
                    ArchivedMediaKind.RoundVideo => "Video message",
                    ArchivedMediaKind.Animation => "Animation",
                    ArchivedMediaKind.Sticker => "Sticker",
                    ArchivedMediaKind.Voice => "Voice message",
                    ArchivedMediaKind.Audio => "Audio",
                    _ => media switch
                    {
                        CapturedMediaKind.Photo => "Photo",
                        CapturedMediaKind.Document => "File",
                        CapturedMediaKind.Other => "Attachment",
                        _ => null,
                    },
                },
            };
        if (text is null)
            return null;
        var prefix = outgoing == true ? "You" : kind == ReaderPeerKind.Group ? sender : null;
        var preview = string.IsNullOrWhiteSpace(prefix) ? text : $"{prefix}: {text}";
        return TruncatePreview(preview);
    }

    private static string ChatRosterFallback(ReaderPeerKind kind, string? username, int? participants)
    {
        if (kind is ReaderPeerKind.Group or ReaderPeerKind.Channel && participants is >= 0)
        {
            string unit = kind == ReaderPeerKind.Channel ? "subscriber" : "member";
            return $"{participants.Value.ToString("N0", CultureInfo.InvariantCulture)} {unit}{(participants == 1 ? "" : "s")}";
        }
        if (!string.IsNullOrWhiteSpace(username))
            return TruncatePreview("@" + username)!;
        return kind switch
        {
            ReaderPeerKind.Person => "Private chat",
            ReaderPeerKind.Group => "Group",
            ReaderPeerKind.Channel => "Channel",
            _ => "Archived chat",
        };
    }

    private static string? TruncatePreview(string? text) =>
        text is { Length: > 140 } ? text[..(char.IsHighSurrogate(text[139]) ? 139 : 140)] : text;

    public ReaderTimeline ReadReaderTimeline(AccountArchive scope, long chat, ReaderTimelineQuery query, long? applicationUser = null,
        ArchiveSourceId? source = null)
    {
        if ((query.Page == ReaderTimelinePage.Latest) != (query.Anchor is null))
            throw new ArgumentException("Invalid conversation page.");
        return _database.Read(db =>
        {
            var summary = RequireChat(db, scope, chat);
            var permitted = source is { } selected && applicationUser is { } user
                ? SourcePeers(db, WorkspaceKey(scope.WorkspaceId), new(user), selected)
                    .Where(peer => peer.AccountId == new TelegramAccountId(scope.AccountId))
                : PermittedPeers(db, scope, applicationUser);
            var route = ReadRoute(db, scope, chat, permitted);
            var boundary = query.Anchor is { } anchor ? route.Key(anchor) : null;
            int? topic = ResolveTopic(db, scope, chat, query.Topic);
            var conversation = InTopic(Conversation(db, route), chat, topic);
            var rows = query.Page switch
            {
                ReaderTimelinePage.Latest or ReaderTimelinePage.Before => TimelineRows(db, route, conversation, boundary, older: true, TimelineSize),
                ReaderTimelinePage.After => TimelineRows(db, route, conversation, boundary, older: false, TimelineSize),
                ReaderTimelinePage.Around => Around(db, route, conversation, boundary!),
                _ => throw new ArgumentException("Invalid conversation page."),
            };
            if (rows.Count > 0)
            {
                if (query.Page is ReaderTimelinePage.Latest or ReaderTimelinePage.Before or ReaderTimelinePage.Around)
                    CompleteTimelineAlbum(db, route, conversation, rows, older: true);
                if (query.Page is ReaderTimelinePage.After or ReaderTimelinePage.Around)
                    CompleteTimelineAlbum(db, route, conversation, rows, older: false);
            }
            var oldest = ConversationEdge(conversation, route, oldest: true)?.Anchor;
            var newest = ConversationEdge(conversation, route, oldest: false)?.Anchor;
            bool older = rows.Count > 0 && rows[0].Anchor != oldest;
            int arrivals = query.SeenThrough is { } seen
                ? Bound(conversation, route, route.Key(seen), older: false).Where(row => !row.Observation.Deleted).Take(100).Count()
                : 0;
            var media = ReaderMediaFor(db, scope, rows.Select(row => new ObservationId(row.Observation)).ToArray());
            var earlierMaps = ReadEarlierLocationMaps(db, scope, rows, media);
            var replies = ReaderReplies(db, scope, rows, permitted);
            var forwards = ReaderForwards(db, scope, rows, permitted);
            var pollDetails = LatestPollDetails(db, scope, rows);
            var reactions = LatestReactions(db, scope, rows);
            var authors = ReadConnectedAuthors(db, scope, applicationUser, rows.Select(row => TelegramAuthor(row.SenderKey)));
            var emoji = ReadCustomEmoji(db, scope, rows.SelectMany(row => EmojiInText(row.Entities))
                .Concat(reactions.Values.SelectMany(EmojiInReactions)));
            var recovered = ReadRecoveredDetails(db, scope, rows.Where(row => !row.Deleted)
                .Select(row => new ObservationId(row.Observation)).ToArray());
            return new ReaderTimeline(scope.AccountId, chat, summary, rows.Select(row => row with
            {
                Media = media.GetValueOrDefault(new(row.Observation), []),
                Reply = replies.GetValueOrDefault(row.Anchor),
                ReplyTo = row.ReplyPeer is not null && replies.GetValueOrDefault(row.Anchor)?.Anchor is null ? null : row.ReplyTo,
                Forward = row.ForwardSource is { } forward ? forwards.GetValueOrDefault(forward) ?? new(null, null) : null,
                Detail = TimelineDetail(row, pollDetails, recovered.GetValueOrDefault(new(row.Observation))?.Detail),
                DetailObservedAt = row.PollId is { } id && pollDetails.TryGetValue(id, out var result)
                    ? result.ObservedAt : recovered.GetValueOrDefault(new(row.Observation))?.CheckedAt ?? row.ObservedAt,
                DetailRecovered = recovered.ContainsKey(new(row.Observation)),
                DetailRecoveredAt = recovered.GetValueOrDefault(new(row.Observation))?.CheckedAt,
                PollHistoryAvailable = row.PollId.HasValue,
                Reactions = reactions.GetValueOrDefault(row.Anchor),
                ConnectedAuthor = TelegramAuthor(row.SenderKey) is { } sender ? authors.GetValueOrDefault(sender) : null,
                EarlierMap = earlierMaps.GetValueOrDefault(row.Observation),
            }).ToArray(),
                older, rows.Count > 0 && rows[^1].Anchor != newest, newest, route.Migration, arrivals, topic, emoji, oldest);
        });
    }

    private static ArchivedMessageDetail? TimelineDetail(ReaderMessage message, Dictionary<long, ReaderPollObservation> polls,
        ArchivedMessageDetail? recovered)
    {
        if (message.PollId is not { } poll || !polls.TryGetValue(poll, out var snapshot))
            return recovered ?? message.Detail;
        if (recovered is ArchivedMessageDetail.Poll supplement && snapshot.Detail is ArchivedMessageDetail.Poll current)
            return supplement with { Closed = current.Closed ?? supplement.Closed, Results = current.Results ?? supplement.Results };
        return snapshot.Detail;
    }

    private static TelegramUserId? TelegramAuthor(string? senderKey) =>
        senderKey is not null && senderKey.StartsWith("1:", StringComparison.Ordinal) &&
        long.TryParse(senderKey.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? new(id) : null;

    private static Dictionary<TelegramUserId, ReaderAccount> ReadConnectedAuthors(ArchiveDbContext db, AccountArchive scope,
        long? applicationUser, IEnumerable<TelegramUserId?> senders)
    {
        if (applicationUser is not { } user)
            return [];
        var ids = senders.OfType<TelegramUserId>().Distinct().ToArray();
        if (ids.Length == 0)
            return [];
        var workspace = new WorkspaceId(scope.WorkspaceId);
        var grants = db.InWorkspace<TelegramAccountGrant>(workspace).Where(row => row.UserId == new ApplicationUserId(user));
        return db.InWorkspace<TelegramAccount>(workspace).Where(row => row.AccountId != new TelegramAccountId(scope.AccountId) &&
                row.Control.SourceEnabled && row.ActiveTelegramUserId != null && ids.Contains(row.ActiveTelegramUserId.Value) &&
                grants.Any(grant => grant.AccountId == row.AccountId))
            .Select(row => new { row.ActiveTelegramUserId, row.AccountId, row.Name }).ToArray()
            .ToDictionary(row => row.ActiveTelegramUserId!.Value, row => new ReaderAccount(row.AccountId.Value, row.Name));
    }

    private static Dictionary<long, ReaderPollObservation> LatestPollDetails(ArchiveDbContext db, AccountArchive scope, List<ReaderMessage> rows)
    {
        var polls = rows.Where(row => row.PollId.HasValue).Select(row => row.PollId!.Value).Distinct().ToArray();
        if (polls.Length == 0)
            return [];
        var snapshots = db.InAccount<ArchivedPollSnapshot>(scope).Where(row => polls.Contains(row.PollId))
            .Select(row => new { row.PollId, row.BatchId, row.Ordinal, row.Batch.ObservedAt, row.Detail });
        return snapshots.GroupBy(row => row.PollId)
            .Select(group => group.OrderByDescending(row => row.BatchId).ThenByDescending(row => row.Ordinal).First())
            .AsEnumerable().ToDictionary(row => row.PollId,
                row => new ReaderPollObservation(new(row.BatchId.Value, row.Ordinal), row.ObservedAt, ArchivedDetailJson.Read(row.Detail)!));
    }

    private static Dictionary<ReaderForwardSource, ReaderForward> ReaderForwards(ArchiveDbContext db, AccountArchive scope,
        List<ReaderMessage> rows, IQueryable<Peer>? permitted = null)
    {
        var sources = rows.Select(row => row.ForwardSource).OfType<ReaderForwardSource>()
            .Where(item => item.Kind.HasValue && item.Peer.HasValue).ToHashSet();
        if (sources.Count == 0)
            return [];
        var sourceIds = sources.Select(item => new SourcePeerId(item.Peer!.Value)).Distinct().ToArray();
        var peers = ReaderPeers(db, scope);
        if (permitted is not null)
            peers = peers.Where(peer => permitted.Any(visible => peer.Id == visible.Id));
        var origins = peers.Where(peer => sourceIds.Contains(peer.SourceId))
            .Select(peer => new { peer.Id, peer.Kind, peer.SourceId, peer.Name }).AsEnumerable()
            .ToDictionary(peer => (peer.Kind, peer.SourceId.Value));
        var originalIds = sources.Where(item => item.Post.HasValue).Select(item => new SourceMessageId(item.Post!.Value)).Distinct().ToArray();
        var peerIds = origins.Values.Select(peer => peer.Id).ToArray();
        var forums = ReaderForums(db, scope);
        var originals = db.InAccount<CurrentConversation>(scope)
            .Where(row => peerIds.Contains(row.PeerId) && originalIds.Contains(row.SourceId))
            .Select(row => new
            {
                row.PeerId, row.SourceId,
                Topic = row.TopicId ?? (forums.Any(forum => forum.Id == row.PeerId) ? CapturedForumTopic.GeneralId : (int?)null),
            }).AsEnumerable().ToDictionary(row => new ReaderAnchor(row.PeerId.Value, row.SourceId.Value), row => row.Topic);
        var forwards = new Dictionary<ReaderForwardSource, ReaderForward>();
        foreach (var item in sources)
        {
            if (!origins.TryGetValue((item.Kind!.Value, item.Peer!.Value), out var peer))
                continue;
            var anchor = item.Post is { } post ? new ReaderAnchor(peer.Id.Value, post) : null;
            forwards[item] = anchor is not null && originals.TryGetValue(anchor, out int? topic)
                ? new(peer.Name, anchor, topic) : new(peer.Name, null);
        }
        return forwards;
    }

    private static Dictionary<ReaderAnchor, ReaderReply> ReaderReplies(ArchiveDbContext db, AccountArchive scope,
        List<ReaderMessage> rows, IQueryable<Peer>? permitted = null)
    {
        var references = rows.Where(row => row.ReplyTo.HasValue).ToArray();
        if (references.Length == 0)
            return [];

        var sourcePeers = references.Select(row => row.ReplyPeer).OfType<TelegramPeer>().Select(peer => new SourcePeerId(peer.Id))
            .Distinct().ToArray();
        var peers = ReaderPeers(db, scope);
        if (permitted is not null)
            peers = peers.Where(peer => permitted.Any(visible => peer.Id == visible.Id));
        var archivedPeers = sourcePeers.Length == 0 ? [] : peers.Where(peer => sourcePeers.Contains(peer.SourceId))
            .Select(peer => new { peer.Id, peer.Kind, peer.SourceId }).AsEnumerable()
            .ToDictionary(peer => new TelegramPeer(peer.Kind, peer.SourceId.Value), peer => peer.Id.Value);
        var targets = new Dictionary<ReaderAnchor, ReaderAnchor>();
        foreach (var row in references)
        {
            if (row.ReplyPeer is null)
                targets.Add(row.Anchor, new(row.Anchor.Chat, row.ReplyTo!.Value));
            else if (archivedPeers.TryGetValue(row.ReplyPeer, out long chat))
                targets.Add(row.Anchor, new(chat, row.ReplyTo!.Value));
        }

        var originals = ReadReplyOriginals(db, scope, targets.Values.ToHashSet());
        var replies = new Dictionary<ReaderAnchor, ReaderReply>();
        foreach (var row in references)
        {
            string? excerpt = row.ReplyQuote is { } quote ? TruncatePreview(ArchivedTextPreview.Conceal(quote.Text, quote.Entities)) : null;
            if (targets.TryGetValue(row.Anchor, out var target) && originals.TryGetValue(target, out var original))
                replies.Add(row.Anchor, original with { Excerpt = excerpt ?? original.Excerpt });
            else if (row.ReplyPeer is not null || excerpt is not null)
                replies.Add(row.Anchor, new(null, null, excerpt, false));
        }
        return replies;
    }

    private static Dictionary<ReaderAnchor, ReaderReply> ReadReplyOriginals(ArchiveDbContext db, AccountArchive scope, HashSet<ReaderAnchor> targets)
    {
        if (targets.Count == 0)
            return [];
        var peers = targets.Select(row => new PeerId(row.Chat)).Distinct().ToArray();
        var ids = targets.Select(row => new SourceMessageId(row.Message)).Distinct().ToArray();
        var candidates = db.InAccount<CurrentConversation>(scope).Where(row => peers.Contains(row.PeerId) && ids.Contains(row.SourceId));
        var documents = db.InAccount<SearchDocument>(scope);
        var observations = db.InAccount<MessageObservationRow>(scope);
        var forums = ReaderForums(db, scope);
        return (from current in candidates
                join document in documents on current.MessageId equals document.MessageId into evidence
                from document in evidence.DefaultIfEmpty()
                select new
                {
                    current.PeerId, current.SourceId, current.Observation.Deleted,
                    Topic = current.TopicId ?? (forums.Any(forum => forum.Id == current.PeerId) ? CapturedForumTopic.GeneralId : (int?)null),
                    Body = current.Observation.Body ?? document.Body,
                    Entities = current.Observation.Body != null ? current.Observation.TextEntities : observations.Where(row => row.Id == document.ObservationId)
                        .Select(row => row.TextEntities).FirstOrDefault(),
                    Sender = current.Observation.SenderDisplay ?? observations.Where(row => row.Id == document.ObservationId)
                        .Select(row => row.SenderDisplay).FirstOrDefault(),
                }).AsEnumerable()
            .Select(row => new ReaderReply(new(row.PeerId.Value, row.SourceId.Value), row.Sender,
                TruncatePreview(ArchivedTextPreview.Conceal(row.Body, row.Entities)), row.Deleted, row.Topic))
            .Where(reply => targets.Contains(reply.Anchor!)).ToDictionary(reply => reply.Anchor!);
    }

    private static TelegramPeer? ReadReplyPeer(TelegramPeerKind? kind, SourcePeerId? peer) =>
        kind is { } type && peer is { } id ? new TelegramPeer(type, id.Value) : null;

    private static CapturedReplyQuote? ReadReplyQuote(string? quote) => quote is null ? null : JsonSerializer.Deserialize<CapturedReplyQuote>(quote);

    private static List<ReaderMessage> Around(ArchiveDbContext db, ConversationRoute route, IQueryable<CurrentConversation> conversation,
        TimelineKey key)
    {
        var exact = TimelineRows(db, route, conversation.Where(row => row.PeerId == key.Chat && row.SourceId == key.Message), null, false, 1)
            .SingleOrDefault() ?? throw MissingTarget();
        var rows = TimelineRows(db, route, conversation, key, true, TimelineSize / 2);
        rows.Add(exact);
        rows.AddRange(TimelineRows(db, route, conversation, key, false, TimelineSize / 2 - 1));
        return rows;
    }

    private static void CompleteTimelineAlbum(ArchiveDbContext db, ConversationRoute route,
        IQueryable<CurrentConversation> conversation, List<ReaderMessage> rows, bool older)
    {
        var edge = older ? rows[0] : rows[^1];
        if (edge.Album is null)
            return;
        // Finish the contiguous album at the open edge without stepping past the requested page boundary.
        var peer = new PeerId(edge.Anchor.Chat);
        long album = long.Parse(edge.Album, CultureInfo.InvariantCulture);
        var continuation = TimelineRows(db, route, conversation.Where(row => row.PeerId == peer), route.Key(edge.Anchor),
            older, TimelineAlbumEdgeSize, album);
        if (older)
            rows.InsertRange(0, continuation);
        else
            rows.AddRange(continuation);
    }

    private static List<ReaderMessage> TimelineRows(ArchiveDbContext db, ConversationRoute route,
        IQueryable<CurrentConversation> conversation, TimelineKey? boundary, bool older, int limit, long? continuingAlbum = null)
    {
        if (boundary is not null)
            conversation = Bound(conversation, route, boundary, older);
        var ordered = older
            ? conversation.OrderByDescending(row => row.PeerId != route.First).ThenByDescending(row => row.SourceId)
            : conversation.OrderBy(row => row.PeerId != route.First).ThenBy(row => row.SourceId);
        var versions = db.InAccount<MessageObservationRow>(route.Scope);
        var media = ReaderAttachments(db, route.Scope);
        var projected = ordered.Take(limit).Select(row => new
        {
            row.PeerId, row.SourceId, row.ObservationId, row.SentAt, row.Observation.Body, row.Observation.EditedAt,
            row.Observation.Batch.ObservedAt, row.Observation.SenderDisplay, row.Observation.Outgoing, row.Observation.ReplyTo,
            row.Observation.ReplyPeerKind, row.Observation.ReplyPeer, row.Observation.ReplyQuote,
            row.Observation.SenderKind, row.Observation.SenderId, row.Observation.TextEntities, row.Observation.Album,
            row.Observation.Detail, row.Observation.PollId,
            row.Observation.Forwarded, row.Observation.ForwardKind, row.Observation.ForwardPeer, row.Observation.ForwardPost,
            row.Observation.Deleted, Versions = versions.Count(version => version.MessageId == row.MessageId),
            PriorSender = row.Observation.Deleted
                ? versions.Where(v => v.MessageId == row.MessageId && v.Id < row.ObservationId &&
                    !v.Deleted && v.Disposition == ObservationDisposition.Current).OrderByDescending(v => v.Id)
                    .Select(v => v.SenderDisplay).FirstOrDefault()
                : null,
            PriorOutgoing = row.Observation.Deleted
                ? versions.Where(v => v.MessageId == row.MessageId && v.Id < row.ObservationId &&
                    !v.Deleted && v.Disposition == ObservationDisposition.Current).OrderByDescending(v => v.Id)
                    .Select(v => v.Outgoing).FirstOrDefault()
                : null,
            PriorAlbum = row.Observation.Deleted
                ? versions.Where(v => v.MessageId == row.MessageId && v.Id < row.ObservationId &&
                    !v.Deleted && v.Disposition == ObservationDisposition.Current).OrderByDescending(v => v.Id)
                    .Select(v => v.Album).FirstOrDefault()
                : null,
            PriorDetail = row.Observation.Deleted || row.Observation.Detail != null
                ? versions.Where(v => v.MessageId == row.MessageId && v.Id < row.ObservationId &&
                    !v.Deleted && v.Disposition == ObservationDisposition.Current).OrderByDescending(v => v.Id)
                    .Select(v => v.Detail).FirstOrDefault()
                : null,
            PriorMediaKind = row.Observation.Deleted
                ? (from version in versions
                   join attachment in media on version.Id equals attachment.ObservationId
                   where version.MessageId == row.MessageId && version.Id < row.ObservationId &&
                         !version.Deleted && version.Disposition == ObservationDisposition.Current
                   orderby version.Id descending, attachment.Position
                   select attachment.DisplayKind ?? (attachment.Kind == CapturedMediaKind.Photo
                       ? ArchivedMediaKind.Photo : attachment.Kind == CapturedMediaKind.Document
                       ? ArchivedMediaKind.File : ArchivedMediaKind.Other)).Select(kind => (ArchivedMediaKind?)kind).FirstOrDefault()
                : null,
        }).AsEnumerable();
        if (continuingAlbum is { } album)
            projected = projected.TakeWhile(row => (row.Album ?? row.PriorAlbum) == album);
        var results = projected.Select(row => new ReaderMessage(new(row.PeerId.Value, row.SourceId.Value), row.ObservationId.Value,
            row.Body, row.SentAt, row.EditedAt, row.ObservedAt, row.SenderDisplay ?? row.PriorSender,
            row.Outgoing ?? row.PriorOutgoing, row.ReplyTo?.Value, row.Deleted, row.Versions, [],
            row.SenderKind is { } kind && row.SenderId is { } id ? $"{(int)kind}:{id.Value}" : null,
            ReadTextEntities(row.TextEntities), Album: (row.Album ?? row.PriorAlbum)?.ToString(CultureInfo.InvariantCulture),
            DeletedMediaKind: row.PriorMediaKind,
            ForwardSource: row.Forwarded ? new(row.ForwardKind, row.ForwardPeer?.Value, row.ForwardPost?.Value) : null,
            Detail: row.Deleted ? ArchivedDetailJson.Read(row.PriorDetail) as ArchivedMessageDetail.Service : ArchivedDetailJson.Read(row.Detail),
            DetailChanged: row.Detail != null && row.PriorDetail != null && row.Detail != row.PriorDetail, PollId: row.PollId,
            ReplyPeer: ReadReplyPeer(row.ReplyPeerKind, row.ReplyPeer), ReplyQuote: ReadReplyQuote(row.ReplyQuote))).ToList();
        if (older)
            results.Reverse();
        return results;
    }

    private static IQueryable<CurrentConversation> Bound(IQueryable<CurrentConversation> rows, ConversationRoute route, TimelineKey key,
        bool older)
    {
        bool first = key.Chat == route.First;
        return older
            ? rows.Where(row => row.PeerId == key.Chat && row.SourceId < key.Message || !first && row.PeerId == route.First)
            : rows.Where(row => row.PeerId == key.Chat && row.SourceId > key.Message || first && row.PeerId != route.First);
    }

    public ReaderHistory ReadReaderHistory(AccountArchive scope, ReaderAnchor anchor, long? after, long? around = null) =>
        History(scope, anchor, after, false, null, around);

    public ReaderHistory ReadReaderHistory(Principal principal, AccountArchive scope, ReaderAnchor anchor, long? after, long? around) =>
        History(scope, anchor, after, false, null, around, principal);

    public ReaderPollHistory ReadReaderPollHistory(AccountArchive scope, ReaderAnchor anchor, ReaderPollCursor? after)
    {
        const int pageSize = 20;
        if (anchor.Message <= 0 || after is { Batch: <= 0 } or { Ordinal: < 0 })
            throw new ArgumentException("Invalid poll history position.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, anchor.Chat);
            var peer = new PeerId(anchor.Chat);
            var message = new SourceMessageId(anchor.Message);
            long? poll = db.InAccount<MessageObservationRow>(scope)
                .Where(row => row.Message.PeerId == peer && row.Message.SourceId == message && row.PollId != null)
                .OrderByDescending(row => row.Id).Select(row => row.PollId).FirstOrDefault();
            if (poll is null)
                throw MissingTarget();
            var query = db.InAccount<ArchivedPollSnapshot>(scope).Where(row => row.PollId == poll.Value);
            if (after is { } start)
            {
                var batch = new CaptureBatchId(start.Batch);
                query = query.Where(row => row.BatchId < batch || row.BatchId == batch && row.Ordinal < start.Ordinal);
            }
            var rows = query.OrderByDescending(row => row.BatchId).ThenByDescending(row => row.Ordinal).Take(pageSize + 1)
                .Select(row => new { row.BatchId, row.Ordinal, row.Batch.ObservedAt, row.Detail }).AsEnumerable()
                .Select(row => new ReaderPollObservation(new(row.BatchId.Value, row.Ordinal), row.ObservedAt, ArchivedDetailJson.Read(row.Detail)!))
                .ToArray();
            return new ReaderPollHistory(rows.Take(pageSize).ToArray(), rows.Length > pageSize ? rows[pageSize - 1].Cursor : null);
        });
    }

    public ReaderEditPreview? ReadPreviousEdit(AccountArchive scope, ReaderAnchor anchor, long current) => _database.Read(db =>
    {
        var peer = new PeerId(anchor.Chat);
        var message = new SourceMessageId(anchor.Message);
        var observation = new ObservationId(current);
        var versions = db.InAccount<MessageObservationRow>(scope).Where(row =>
            row.Message.PeerId == peer && row.Message.SourceId == message && !row.Deleted &&
            row.Disposition == ObservationDisposition.Current);
        if (!versions.Any(row => row.Id == observation && row.EditedAt != null))
            throw MissingTarget();
        return versions.Where(row => row.Id < observation).OrderByDescending(row => row.Id)
            .Select(row => new { row.Body, row.TextEntities, row.Batch.ObservedAt }).Take(1).AsEnumerable()
            .Select(row => new ReaderEditPreview(ArchivedTextPreview.Conceal(row.Body, row.TextEntities), row.ObservedAt)).FirstOrDefault();
    });

    public ReaderHistoryCounts ReadHistoryCounts(AccountArchive scope, long chat, long? applicationUser = null) => _database.Read(db =>
    {
        RequireChat(db, scope, chat);
        return HistoryCounts(ChangedConversation(db, ReadRoute(db, scope, chat, PermittedPeers(db, scope, applicationUser))));
    });

    private static ReaderHistoryCounts HistoryCounts(IQueryable<CurrentConversation> changed)
    {
        var totals = changed.GroupBy(row => row.Observation.Deleted)
            .Select(group => new { Deleted = group.Key, Count = group.Count() }).ToArray();
        return new ReaderHistoryCounts(totals.SingleOrDefault(row => !row.Deleted)?.Count ?? 0,
            totals.SingleOrDefault(row => row.Deleted)?.Count ?? 0);
    }

    private static IQueryable<CurrentConversation> ChangedConversation(ArchiveDbContext db, ConversationRoute route) =>
        Conversation(db, route).Where(row => row.Observation.Deleted || row.Observation.EditedAt != null);

    public ReaderEditedPage ReadEditedMessages(AccountArchive scope, long chat, string? text, ReaderEditedCursor? after, long? applicationUser = null)
    {
        const int pageSize = 20;
        string? filter = text?.Trim().ToLowerInvariant();
        if (filter?.Length > 128 || after is { Observation: <= 0 })
            throw new ArgumentException("Invalid edited message filter.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var route = ReadRoute(db, scope, chat, PermittedPeers(db, scope, applicationUser));
            var edited = ChangedConversation(db, route).Where(row => !row.Observation.Deleted);
            var forums = ReaderForums(db, scope);
            if (!string.IsNullOrEmpty(filter))
                edited = edited.Where(row => row.Observation.Body != null && row.Observation.Body.ToLower().Contains(filter));
            int count = edited.Count();
            if (after is { } cursor)
            {
                var observation = new ObservationId(cursor.Observation);
                edited = edited.Where(row => row.Observation.EditedAt < cursor.EditedAt ||
                    row.Observation.EditedAt == cursor.EditedAt && row.ObservationId < observation);
            }
            var rows = edited.OrderByDescending(row => row.Observation.EditedAt).ThenByDescending(row => row.ObservationId)
                .Take(pageSize + 1).Select(row => new { row.PeerId, row.SourceId, row.ObservationId,
                    row.Observation.Body, row.Observation.TextEntities, row.Observation.EditedAt,
                    Topic = row.TopicId ?? (forums.Any(forum => forum.Id == row.PeerId) ? CapturedForumTopic.GeneralId : (int?)null) })
                .AsEnumerable().Select(row => new ReaderEditedMessage(new(row.PeerId.Value, row.SourceId.Value),
                    row.ObservationId.Value, TruncatePreview(ArchivedTextPreview.Conceal(row.Body, row.TextEntities)),
                    row.EditedAt!.Value, row.Topic)).ToArray();
            var last = rows.Length > pageSize ? rows[pageSize - 1] : null;
            return new ReaderEditedPage(count, rows.Take(pageSize).ToArray(), last is null ? null : new(last.EditedAt, last.Observation));
        });
    }

    public ReaderDeletedPage ReadDeletedMessages(AccountArchive scope, long chat, string? text, ReaderDeletedCursor? after, long? applicationUser = null)
    {
        const int pageSize = 20;
        string? filter = text?.Trim().ToLowerInvariant();
        if (filter?.Length > 128 || after is { Observation: <= 0 })
            throw new ArgumentException("Invalid deleted message filter.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var retained = db.InAccount<SearchDocument>(scope);
            var observations = db.InAccount<MessageObservationRow>(scope);
            var forums = ReaderForums(db, scope);
            var route = ReadRoute(db, scope, chat, PermittedPeers(db, scope, applicationUser));
            var deleted = from row in ChangedConversation(db, route)
                          where row.Observation.Deleted
                          join document in retained on row.MessageId equals document.MessageId into documents
                          from document in documents.DefaultIfEmpty()
                          select new { row.PeerId, row.SourceId, row.ObservationId, row.TopicId, row.Observation.Batch.ObservedAt, document.Body,
                              RetainedObservation = (ObservationId?)document.ObservationId };
            if (!string.IsNullOrEmpty(filter))
                deleted = deleted.Where(row => row.Body != null && row.Body.ToLower().Contains(filter));
            int count = deleted.Count();
            if (after is { } cursor)
            {
                var observation = new ObservationId(cursor.Observation);
                deleted = deleted.Where(row => row.ObservedAt < cursor.ObservedAt ||
                    row.ObservedAt == cursor.ObservedAt && row.ObservationId < observation);
            }
            var rows = deleted.OrderByDescending(row => row.ObservedAt).ThenByDescending(row => row.ObservationId).Take(pageSize + 1)
                .Select(row => new { row.PeerId, row.SourceId, row.ObservationId, row.ObservedAt, row.Body,
                    Topic = row.TopicId ?? (forums.Any(forum => forum.Id == row.PeerId) ? CapturedForumTopic.GeneralId : (int?)null),
                    Entities = observations.Where(item => (ObservationId?)item.Id == row.RetainedObservation)
                        .Select(item => item.TextEntities).FirstOrDefault() })
                .AsEnumerable().Select(row => new ReaderDeletedMessage(new(row.PeerId.Value, row.SourceId.Value),
                    row.ObservationId.Value, TruncatePreview(ArchivedTextPreview.Conceal(row.Body, row.Entities)),
                    row.ObservedAt, row.Topic)).ToArray();
            var last = rows.Length > pageSize ? rows[pageSize - 1] : null;
            return new ReaderDeletedPage(count, rows.Take(pageSize).ToArray(), last is null ? null : new(last.ObservedAt, last.Observation));
        });
    }

    public ReaderHistory ReadRetainedObservation(AccountArchive scope, ReaderAnchor anchor, long? observation) =>
        History(scope, anchor, null, true, observation);

    private ReaderHistory History(AccountArchive scope, ReaderAnchor anchor, long? after, bool retained, long? observation, long? around = null,
        Principal? principal = null)
    {
        if (anchor.Message <= 0 || after is <= 0 || observation is <= 0 || around is <= 0 || (after is not null && around is not null))
            throw new ArgumentException("Invalid message history position.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, anchor.Chat);
            var chat = new PeerId(anchor.Chat);
            if (principal is not null && (principal.Workspace != scope.WorkspaceId ||
                !VisiblePeers(db, WorkspaceKey(scope.WorkspaceId), new(principal.ApplicationUser), db.InAccount<Peer>(scope))
                    .Any(peer => peer.Id == chat)))
                throw MissingTarget();
            var source = new SourceMessageId(anchor.Message);
            if (retained && observation is null)
            {
                var history = db.InAccount<MessageObservationRow>(scope);
                observation = db.InAccount<SearchDocument>(scope).Where(row => row.PeerId == chat &&
                    row.SourceId == source && row.Deleted && history.Any(saved => saved.Id == row.ObservationId && !saved.Deleted))
                    .Select(row => (ObservationId?)row.ObservationId)
                    .SingleOrDefault()?.Value;
                if (observation is null)
                {
                    if (!db.InAccount<CurrentConversation>(scope).Any(row => row.PeerId == chat && row.SourceId == source && row.Observation.Deleted))
                        return new ReaderHistory(scope.AccountId, anchor, [], null);
                    var prior = history.Where(row => row.Message.PeerId == chat && row.Message.SourceId == source &&
                        !row.Deleted && row.Disposition == ObservationDisposition.Current)
                        .OrderByDescending(row => row.Id).Select(row => (ObservationId?)row.Id).FirstOrDefault();
                    observation = prior?.Value;
                    if (observation is null)
                        return new ReaderHistory(scope.AccountId, anchor, [], null);
                }
            }

            var observations = db.InAccount<MessageObservationRow>(scope).Where(row => row.Message.PeerId == chat &&
                row.Message.SourceId == source);
            ObservationId? earlier = null;
            if (around is { } target)
            {
                var selected = new ObservationId(target);
                if (!observations.Any(row => row.Id == selected))
                    throw MissingTarget();
                earlier = observations.Where(row => row.Id < selected).OrderByDescending(row => row.Id)
                    .Skip(HistorySize / 2).Select(row => (ObservationId?)row.Id).FirstOrDefault();
            }
            var start = earlier ?? new ObservationId(after ?? 0);
            var requested = new ObservationId(observation ?? 0);
            var query = observations.Where(row => row.Id > start);
            if (observation.HasValue)
                query = query.Where(row => row.Id == requested && !row.Deleted && row.Disposition == ObservationDisposition.Current);

            var rows = query.OrderBy(row => row.Id).Take(HistorySize + 1)
                .Select(row => new { row.Id, row.Body, row.SentAt, row.EditedAt, row.Batch.ObservedAt, row.SenderDisplay,
                    row.Batch.Origin, row.Disposition, row.Deleted, row.TextEntities, row.Detail }).ToList();
            if (rows.Count == 0 && after is null)
                throw MissingTarget();
            var media = ReaderMediaFor(db, scope, rows.Take(HistorySize).Select(row => row.Id).ToArray(), compare: !retained);
            var current = retained ? null : db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == chat && row.SourceId == source)
                .Select(row => (ObservationId?)row.ObservationId).SingleOrDefault()?.Value;
            bool firstSeenEdited = !retained && observations.Where(row => !row.Deleted)
                .OrderBy(row => row.Id).Select(row => row.EditedAt.HasValue).FirstOrDefault();
            var revisions = rows.Take(HistorySize).Select(row => new ReaderRevision(
                row.Id.Value, row.Body, row.SentAt, row.EditedAt, row.ObservedAt, row.SenderDisplay, row.Origin,
                row.Disposition switch
                {
                    ObservationDisposition.Historical => ReaderResolution.Historical,
                    ObservationDisposition.Unresolved => ReaderResolution.Unresolved,
                    _ => ReaderResolution.Confirmed,
                }, row.Deleted, media.GetValueOrDefault(row.Id, []), ReadTextEntities(row.TextEntities), ArchivedDetailJson.Read(row.Detail),
                retained ? null : MediaSignature(scope, media.GetValueOrDefault(row.Id, [])))).ToArray();
            return new ReaderHistory(scope.AccountId, anchor, revisions, rows.Count > HistorySize ? rows[HistorySize - 1].Id.Value : null,
                current, firstSeenEdited, ReadCustomEmoji(db, scope, revisions.SelectMany(row => EmojiInText(row.Entities))), earlier is not null);
        });
    }

    private static ArchivedTextEntity[]? ReadTextEntities(string? saved) =>
        saved is null ? null : JsonSerializer.Deserialize<ArchivedTextEntity[]>(saved);

    public byte[]? ReadReaderThumbnail(AccountArchive scope, MediaRevisionId revision, long applicationUser) =>
        _database.Read(db =>
        {
            var permitted = VisiblePeers(db, new(scope.WorkspaceId), new(applicationUser), db.InAccount<Peer>(scope));
            return db.InAccount<MediaRevision>(scope)
                .Where(item => item.Id == revision && item.Thumbnail != null &&
                    permitted.Any(peer => peer.Id == item.Observation.Message.PeerId))
                .Select(item => item.Thumbnail).SingleOrDefault();
        });

    private static Dictionary<ObservationId, IReadOnlyList<ReaderMedia>> ReaderMediaFor(ArchiveDbContext db, AccountArchive scope,
        ObservationId[] observations, bool compare = false, MediaRevisionId? only = null, bool includeAll = false,
        MediaRevisionId[]? selected = null)
    {
        if (observations.Length == 0)
            return [];
        var jobs = db.InAccount<ArchiveJob>(scope).Where(job => job.Kind == ArchiveJobKind.Media);
        var peers = db.InAccount<Peer>(scope);
        var owners = db.InAccount<AccountControl>(scope);
        var mediaQuery = ReaderAttachments(db, scope, includeHistoricalPlaceholders: compare);
        if (selected is not null)
            mediaQuery = mediaQuery.Where(item => selected.Contains(item.Id));
        var rows = from media in mediaQuery
                   where observations.Contains(media.ObservationId) && (only == null ? includeAll || media.Position < 256 : media.Id == only)
                   join peer in peers on media.Observation.Message.PeerId equals peer.Id
                   join control in owners on media.AccountId equals control.AccountId
                   join job in jobs on (MediaRevisionId?)media.Id equals job.MediaId into matches
                   from job in matches.DefaultIfEmpty()
                   orderby media.ObservationId, media.Position
                   select new
                   {
                       media.Id, media.ObservationId, media.Position, media.FileName, media.Kind, media.DisplayKind,
                       Source = compare ? media.SourceId : null, media.Mime,
                       Length = media.Length ?? (media.Acquisition != null && media.Acquisition!.Phase == MediaRecoveryPhase.Available &&
                           !media.Acquisition!.Damaged ? (long?)media.Acquisition!.Received : null),
                       Width = media.Width ?? (media.Acquisition == null ? null : media.Acquisition!.VerifiedWidth),
                       Height = media.Height ?? (media.Acquisition == null ? null : media.Acquisition!.VerifiedHeight),
                       CapturedLength = media.Length, CapturedWidth = media.Width, CapturedHeight = media.Height,
                       media.DurationSeconds,
                       HasThumbnail = media.Thumbnail != null,
                       HasLocator = media.ProtectedLocator != null,
                       Damaged = media.Acquisition != null && media.Acquisition!.Damaged,
                       Phase = media.Acquisition == null ? null : (MediaRecoveryPhase?)media.Acquisition!.Phase,
                       Preview = media.Acquisition == null ? null : media.Acquisition!.Preview,
                       Status = job == null ? null : (ArchiveJobStatus?)job.Status,
                       Condition = (job == null ? null : job.Condition) ?? (media.Acquisition == null ? null : media.Acquisition!.Outcome),
                       OutcomeAt = media.Acquisition == null || job != null && job.Condition != null &&
                           job.Condition != media.Acquisition!.Outcome ? null : media.Acquisition!.OutcomeAt,
                       peer.Selected, control.Paused, control.SourceEnabled,
                   };
        var found = rows.ToArray();
        var transcripts = ReadTranscriptHeads(db, scope, found.Where(row => SupportsTranscript(row.DisplayKind, row.Mime))
            .Select(row => row.Id).ToArray());
        return found.GroupBy(row => row.ObservationId).ToDictionary(group => group.Key,
            group => (IReadOnlyList<ReaderMedia>)group.Select(row => new ReaderMedia(row.Id.Value, row.FileName,
                row.Preview?.Mime(), MediaAvailability(row.Status, row.Condition, row.Damaged, row.Phase, row.HasLocator,
                    row.Selected, row.Paused, row.SourceEnabled), row.DisplayKind ?? (row.Kind == CapturedMediaKind.Photo
                    ? ArchivedMediaKind.Photo : row.Kind == CapturedMediaKind.Document ? ArchivedMediaKind.File : ArchivedMediaKind.Other),
                row.Length, row.Width, row.Height, row.DurationSeconds, row.Condition, compare
                    ? JsonSerializer.Serialize(new { row.Position, row.Kind, row.Source, row.Mime, Length = row.CapturedLength,
                        Width = row.CapturedWidth, Height = row.CapturedHeight, row.DurationSeconds, row.FileName })
                    : null, transcripts.GetValueOrDefault(row.Id), row.Mime, row.Phase == MediaRecoveryPhase.Available, row.Position,
                row.HasThumbnail, row.OutcomeAt)).ToArray());
    }

    private static string MediaSignature(AccountArchive scope, IReadOnlyList<ReaderMedia> media) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.WorkspaceId, scope.AccountId, Attachments = media.Select(item => item.ComparisonKey),
        })));

    private static ReaderMediaAvailability MediaAvailability(ArchiveJobStatus? status, ArchiveJobCondition? condition, bool damaged,
        MediaRecoveryPhase? phase, bool locator, bool selected, bool paused, bool enabled)
    {
        if (damaged || condition is ArchiveJobCondition.OriginalMissing or ArchiveJobCondition.IntegrityRepair)
            return ReaderMediaAvailability.Repair;
        if (phase == MediaRecoveryPhase.Available)
            return ReaderMediaAvailability.Available;
        if (status == ArchiveJobStatus.NeedsAttention || condition == ArchiveJobCondition.AutomaticRetriesStopped)
            return ReaderMediaAvailability.Failed;
        if (!locator || status == ArchiveJobStatus.SourceUnavailable ||
            condition is ArchiveJobCondition.SourceRevisionUnavailable or ArchiveJobCondition.LegacyMediaReasonUnknown)
            return ReaderMediaAvailability.Unavailable;
        if (!selected)
            return ReaderMediaAvailability.Filtered;
        if (status == ArchiveJobStatus.Cancelled)
            return ReaderMediaAvailability.Unavailable;
        if (paused || status == ArchiveJobStatus.Paused)
            return ReaderMediaAvailability.Paused;
        if (!enabled || status == ArchiveJobStatus.Waiting || condition == ArchiveJobCondition.WaitingForChatAccess)
            return ReaderMediaAvailability.Waiting;
        return status switch
        {
            ArchiveJobStatus.Running => ReaderMediaAvailability.Downloading,
            ArchiveJobStatus.RetryScheduled => ReaderMediaAvailability.RetryScheduled,
            _ => ReaderMediaAvailability.Pending,
        };
    }

    public ReaderSearchResult SearchReader(AccountArchive scope, ReaderSearchQuery query, long? applicationUser = null, CancellationToken cancellation = default)
    {
        if (query.Text is null)
            throw new ArgumentException("Enter an archive search term.");
        string[] words = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int cursors = (query.After.HasValue ? 1 : 0) + (query.ChatAfter.HasValue ? 1 : 0) + (query.TranscriptAfter.HasValue ? 1 : 0);
        if (words.Length is 0 or > 16 || Encoding.UTF8.GetByteCount(query.Text.Trim()) > 256 ||
            query.Chat is <= 0 || query.After is <= 0 || query.ChatAfter is <= 0 || query.TranscriptAfter is <= 0 || cursors > 1 ||
            query.Topic.HasValue && query.Chat is null)
            throw new ArgumentException("Invalid archive search.");
        var terms = words.Where(word => word.EnumerateRunes().Any(rune => Rune.IsLetter(rune) || Rune.IsNumber(rune))).ToArray();
        if (query.TagScope is { } tagScope)
        {
            if (!Enum.IsDefined(tagScope) || query.Chat.HasValue != (tagScope == ReaderTagScope.Chat) ||
                query.ChatAfter.HasValue || query.TranscriptAfter.HasValue || ReaderTag.SearchPrefix(query.Text) is not { } prefix)
                throw new ArgumentException("Invalid archive tag or tag scope.");
            terms = [prefix];
        }
        return _database.ReadViewer(db =>
        {
            var effective = query;
            if (query.Chat is { } chat)
            {
                RequireChat(db, scope, chat);
                effective = query with { Topic = ResolveTopic(db, scope, chat, query.Topic) };
            }
            else
                RequireReaderAccount(db, scope);
            if (terms.Length == 0)
                return new ReaderSearchResult(scope.AccountId, [], [], 0, 0, null, null);
            var results = _database.Search(db, scope, effective, terms, SelectedChatsUser(db, scope, applicationUser));
            var topics = ReadSourceTopics(db, scope,
                results.Messages.Select(item => item.Anchor).Concat(results.Transcripts?.Select(item => item.Anchor) ?? []));
            return results with
            {
                Messages = results.Messages.Select(item => item with { Topic = topics.GetValueOrDefault(item.Anchor) }).ToArray(),
                Transcripts = results.Transcripts?.Select(item => item with { Topic = topics.GetValueOrDefault(item.Anchor) }).ToArray(),
            };
        }, cancellation);
    }

    public ReaderPreferences ReadReaderPreferences(long workspace, long applicationUser) => _database.Read(db =>
    {
        var key = WorkspaceKey(workspace);
        var user = new ApplicationUserId(applicationUser);
        return Preferences(db, key, user, Settings(db, key, user));
    });

    public ReaderPreferences SaveReaderPreferences(long workspace, long applicationUser, ReaderPreferenceChange change) => _database.Write(db =>
    {
        var key = WorkspaceKey(workspace);
        var user = new ApplicationUserId(applicationUser);
        var settings = Settings(db, key, user) ?? db.Add(new ReaderSettings { WorkspaceId = key, UserId = user }).Entity;
        switch (change)
        {
            case ReaderPreferenceChange.Location location:
                var scope = new AccountArchive(workspace, location.Account);
                if (location.Chat is { } chat)
                    RequireChat(db, scope, chat);
                else
                    RequireReaderAccount(db, scope);
                settings.AccountId = new(location.Account);
                settings.PeerId = location.Chat is { } selected ? new(selected) : null;
                break;
            case ReaderPreferenceChange.SetTheme theme:
                if (theme.ExpectedRevision < 0 || !Enum.IsDefined(theme.Theme))
                    throw new ArgumentException("Invalid reader theme.");
                if (settings.Revision != theme.ExpectedRevision)
                    throw new ReaderPreferenceConflictException();
                settings.Theme = theme.Theme;
                settings.Revision = checked(settings.Revision + 1);
                break;
            default:
                throw new ArgumentException("Unknown reader preference.");
        }
        return Preferences(db, key, user, settings);
    });

    private static ReaderSettings? Settings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<ReaderSettings>(workspace).SingleOrDefault(row => row.UserId == user);

    private static ReaderPreferences Preferences(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user, ReaderSettings? settings)
    {
        bool missingTarget = settings?.AccountId is { } account &&
            !AccountGrants(db, workspace, user).Any(row => row.AccountId == account) &&
            !ChatGrants(db, workspace, user).Any(row => row.AccountId == account &&
                (settings.PeerId == null || row.PeerId == settings.PeerId));
        return new(missingTarget ? null : settings?.AccountId?.Value, missingTarget ? null : settings?.PeerId?.Value,
            missingTarget, settings?.Theme ?? ReaderTheme.System, settings?.Revision ?? 0);
    }

    private static TelegramAccount RequireReaderAccount(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<TelegramAccount>(scope).SingleOrDefault() ?? throw MissingTarget();

    private static ReaderChat RequireChat(ArchiveDbContext db, AccountArchive scope, long chat)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        var id = new PeerId(chat);
        var row = (from peer in db.InAccount<Peer>(scope)
                   join account in db.InAccount<TelegramAccount>(scope) on peer.AccountId equals account.AccountId
                   where peer.Id == id
                   select new { peer, account.Name, account.Policy.Desired, account.Policy.Applied }).SingleOrDefault();
        return row is null ? throw MissingTarget() : ChatSummary(row.peer, row.Name, row.Desired, row.Applied);
    }

    private static ReaderChat ChatSummary(Peer peer, string accountName, PolicyRevision desired, PolicyRevision applied) =>
        new(peer.AccountId.Value, accountName, peer.Id.Value, peer.Name, peer.Selected, desired.Value, applied.Value,
            (ReaderPeerKind)peer.Kind);

    private static IQueryable<Peer>? PermittedPeers(ArchiveDbContext db, AccountArchive scope, long? applicationUser) =>
        applicationUser is { } user
            ? VisiblePeers(db, WorkspaceKey(scope.WorkspaceId), new(user), db.InAccount<Peer>(scope))
            : null;

    private static ConversationRoute ReadRoute(ArchiveDbContext db, AccountArchive scope, long chat, IQueryable<Peer>? permittedPeers = null)
    {
        var id = new PeerId(chat);
        var migrations = db.InAccount<ChatMigration>(scope).Where(row => row.PredecessorId == id || row.SuccessorId == id);
        if (permittedPeers is not null)
            migrations = migrations.Where(row => permittedPeers.Any(peer => peer.Id == row.PredecessorId) &&
                (row.SuccessorId == null || permittedPeers.Any(peer => peer.Id == row.SuccessorId)));
        var row = migrations
            .Include(row => row.Predecessor).Include(row => row.Successor)
            .OrderBy(row => row.SuccessorId == null).ThenBy(row => row.ObservedAt).FirstOrDefault();
        var migration = row is null ? null : new ReaderMigration(row.PredecessorId.Value, row.Predecessor.Name,
            row.SuccessorId?.Value, row.Successor?.Name, row.State);
        long? other = migration?.RelatedChat(chat);
        return new(scope, id, other is { } linked ? new PeerId(linked) : null,
            other.HasValue ? row!.PredecessorId : id, migration);
    }

    private static IQueryable<CurrentConversation> Conversation(ArchiveDbContext db, ConversationRoute route) =>
        db.InAccount<CurrentConversation>(route.Scope).Where(row => row.PeerId == route.Chat || row.PeerId == route.Other);

    private static ConversationBoundary? ConversationEdge(IQueryable<CurrentConversation> conversation, ConversationRoute route, bool oldest)
    {
        var last = route.First == route.Chat ? route.Other ?? route.Chat : route.Chat;
        var preferred = oldest ? route.First : last;
        var fallback = oldest ? last : route.First;
        return InPeer(preferred) ?? (fallback == preferred ? null : InPeer(fallback));

        ConversationBoundary? InPeer(PeerId peer)
        {
            var messages = conversation.Where(row => row.PeerId == peer);
            var ordered = oldest ? messages.OrderBy(row => row.SourceId) : messages.OrderByDescending(row => row.SourceId);
            var row = ordered.Select(item => new { item.SourceId, item.SentAt }).FirstOrDefault();
            return row is null ? null : new(new ReaderAnchor(peer.Value, row.SourceId.Value), row.SentAt);
        }
    }

    private sealed record ConversationBoundary(ReaderAnchor Anchor, long? SentAt);

    private sealed record TimelineKey(PeerId Chat, SourceMessageId Message);
    private sealed record ConversationRoute(AccountArchive Scope, PeerId Chat, PeerId? Other, PeerId First, ReaderMigration? Migration)
    {
        internal TimelineKey Key(ReaderAnchor anchor)
        {
            var id = new PeerId(anchor.Chat);
            if (anchor.Message <= 0 || id != Chat && id != Other)
                throw MissingTarget();
            return new(id, new(anchor.Message));
        }
    }
}
