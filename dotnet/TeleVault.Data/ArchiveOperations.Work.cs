using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int ClaimSeconds = 30;
    private static readonly int[] RetryDelays = [1, 5, 30, 120];
    private readonly JobOwnerId _owner = new(Guid.NewGuid());
    private readonly ConcurrentDictionary<(AccountArchive Scope, JobAttemptId Attempt), long> _live = new();

    private bool IsLive(AccountArchive scope, JobAttemptId attempt) =>
        _live.TryGetValue((scope, attempt), out var renewed) && ClaimIsFresh(renewed);

    private static bool ClaimIsFresh(long renewed) =>
        Stopwatch.GetElapsedTime(renewed) < TimeSpan.FromSeconds(ClaimSeconds);

    private void TrackClaim(AccountArchive scope, long attempt) =>
        _live[(scope, new(attempt))] = Stopwatch.GetTimestamp();

    private static long RetryAt(long now, int delay) => now + delay + Random.Shared.Next(delay / 5 + 1);

    private JobAttempt StartClaim(ArchiveDbContext db, ArchiveJob job, LiveCaptureAuthority authority)
    {
        var attempt = new JobAttempt
        {
            WorkspaceId = job.WorkspaceId, AccountId = job.AccountId, JobId = job.Id, Id = new(db.AllocateId()),
            Owner = _owner, Generation = new(authority.Generation), PolicyRevision = new(authority.PolicyRevision),
            ControlRevision = new(authority.ControlRevision), Episode = job.Episode, ExpiresAt = Now + ClaimSeconds,
        };
        db.Add(attempt);
        job.AttemptId = attempt.Id;
        job.Status = ArchiveJobStatus.Running;
        job.Condition = null;
        Notify(db, authority.Scope, ArchiveResource.Work);
        return attempt;
    }

    private static void FinishClaim(ArchiveJob job, JobAttempt attempt, AttemptOutcome outcome, ArchiveJobStatus status,
        ArchiveJobCondition? condition = null, long eligibleAt = 0)
    {
        attempt.Result = outcome;
        job.Status = status;
        job.AttemptId = null;
        job.Condition = condition;
        job.EligibleAt = eligibleAt;
    }

    private static void FinishSuccessfulClaim(ArchiveJob job, JobAttempt attempt, bool complete, long observedAt)
    {
        FinishClaim(job, attempt, complete ? AttemptOutcome.Complete : AttemptOutcome.Progress,
            complete ? ArchiveJobStatus.Complete : ArchiveJobStatus.Ready);
        job.LastSuccessAt = observedAt;
    }

    private static void Requeue(ArchiveDbContext db, AccountArchive scope)
    {
        var running = db.InAccount<ArchiveJob>(scope).Where(row => row.Status == ArchiveJobStatus.Running &&
            row.Kind != ArchiveJobKind.Projection);
        db.InAccount<JobAttempt>(scope).Where(row => row.Result == null && running.Any(job => job.Id == row.JobId))
            .ExecuteUpdate(setters => setters.SetProperty(row => row.Result, AttemptOutcome.Cancelled));
        running.ExecuteUpdate(setters => setters.SetProperty(row => row.Status, ArchiveJobStatus.Ready)
            .SetProperty(row => row.AttemptId, (JobAttemptId?)null));
        db.InAccount<MediaAcquisition>(scope).Where(row => row.Reserved > 0)
            .ExecuteUpdate(setters => setters.SetProperty(row => row.Reserved, 0L));
        Notify(db, scope, ArchiveResource.Work);
    }

    public void RecoverBulkWork(AccountArchive scope) => Write(db => RecoverInterrupted(db, scope, Now));

    public void SuspendBulkWork(AccountArchive scope) => Write(db =>
    {
        if (db.InAccount<ArchiveJob>(scope).Any(row => row.Status == ArchiveJobStatus.Running &&
            row.Kind != ArchiveJobKind.Projection))
            Requeue(db, scope);
    });

    private void RecoverInterrupted(ArchiveDbContext db, AccountArchive scope, long now)
    {
        var running = db.InAccount<ArchiveJob>(scope).Where(row => row.Status == ArchiveJobStatus.Running &&
            row.Kind != ArchiveJobKind.Projection);
        var open = db.InAccount<JobAttempt>(scope).Where(row => row.Result == null);
        var liveIds = new List<JobAttemptId>();
        foreach (var entry in _live)
        {
            if (!ClaimIsFresh(entry.Value))
                _live.TryRemove(entry);
            else if (entry.Key.Scope == scope)
                liveIds.Add(entry.Key.Attempt);
        }
        var interrupted = (from job in running
            join attempt in open on new { JobId = job.Id, job.AttemptId } equals new { attempt.JobId, AttemptId = (JobAttemptId?)attempt.Id }
            where attempt.Owner != _owner || !liveIds.Contains(attempt.Id) || attempt.ExpiresAt <= now
            orderby job.Id
            select new { job, attempt }).Take(100).ToList();
        foreach (var match in interrupted)
        {
            bool attention = match.job.Failures >= RetryDelays.Length;
            FinishClaim(match.job, match.attempt, AttemptOutcome.Interrupted,
                attention ? ArchiveJobStatus.NeedsAttention : ArchiveJobStatus.RetryScheduled,
                eligibleAt: attention ? 0 : RetryAt(now, RetryDelays[match.job.Failures]));
            match.job.Failures = Math.Min(match.job.Failures + 1, RetryDelays.Length + 1);
        }
        if (interrupted.Count == 0)
            return;
        var ids = interrupted.Select(match => match.job.Id).ToArray();
        db.InAccount<MediaAcquisition>(scope).Where(row => ids.Contains(row.JobId))
            .ExecuteUpdate(setters => setters.SetProperty(row => row.Reserved, 0L));
        Notify(db, scope, ArchiveResource.Work);
        db.SaveChanges();
    }

    private static bool HasClaimSlot(ArchiveDbContext db, AccountArchive scope, bool media = false)
    {
        var workspace = new WorkspaceId(scope.WorkspaceId);
        var account = new TelegramAccountId(scope.AccountId);
        var running = db.Set<ArchiveJob>().Where(row => row.Status == ArchiveJobStatus.Running &&
            row.Kind != ArchiveJobKind.Projection);
        if (media)
            return running.Where(row => row.Kind == ArchiveJobKind.Media).Take(MediaTransferLimits.ConcurrentFiles).Count() <
                MediaTransferLimits.ConcurrentFiles;
        var other = running.Where(row => row.Kind != ArchiveJobKind.Media)
            .Select(row => new { row.WorkspaceId, row.AccountId }).Take(2).ToList();
        return other.Count < 2 && !other.Any(row => row.WorkspaceId == workspace && row.AccountId == account);
    }

    public async Task RenewBulkClaimUntilAsync(LiveCaptureAuthority authority, long job, long attempt, CancellationToken completed)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(completed))
            {
                bool renewed = _database.Write(db =>
                {
                    var lease = OwnedJob(db, authority, job, attempt);
                    if (lease is null)
                        return false;
                    lease.Value.Attempt.ExpiresAt = Now + ClaimSeconds;
                    return true;
                }, success =>
                {
                    if (success)
                        TrackClaim(authority.Scope, attempt);
                });
                if (!renewed)
                    return;
            }
        }
        catch (OperationCanceledException) when (completed.IsCancellationRequested) { }
        finally { _live.TryRemove((authority.Scope, new(attempt)), out _); }
    }

    private (ArchiveJob Job, JobAttempt Attempt)? OwnedJob(ArchiveDbContext db, LiveCaptureAuthority authority, long jobId, long attemptId)
    {
        var id = new ArchiveJobId(jobId);
        var token = new JobAttemptId(attemptId);
        if (!IsLive(authority.Scope, token) || !HasAuthority(db, authority))
            return null;

        var generation = new OwnershipGeneration(authority.Generation);
        var control = new ControlRevision(authority.ControlRevision);
        var revision = new PolicyRevision(authority.PolicyRevision);
        long now = Now;
        var jobs = db.InAccount<ArchiveJob>(authority.Scope);
        var attempts = db.InAccount<JobAttempt>(authority.Scope);
        var match = (from job in jobs
            join attempt in attempts on new { JobId = job.Id, Id = token } equals new { attempt.JobId, attempt.Id }
            where job.Id == id && job.Status == ArchiveJobStatus.Running && job.AttemptId == token &&
                job.Peer.Selected && attempt.Result == null && attempt.Episode == job.Episode &&
                attempt.Owner == _owner && attempt.ExpiresAt > now && attempt.Generation == generation &&
                attempt.ControlRevision == control && attempt.PolicyRevision == revision
            select new { job, attempt }).SingleOrDefault();
        return match is null ? null : (match.job, match.attempt);
    }

    public TelegramHistoryClaim? TryClaimTelegramHistory(LiveCaptureAuthority authority)
    {
        var scope = authority.Scope;
        return _database.Write<TelegramHistoryClaim?>(db =>
        {
            if (!HasAuthority(db, authority))
                return null;
            long now = Now;
            RecoverInterrupted(db, scope, now);
            if (!HasClaimSlot(db, scope))
                return null;

            bool backfillRunning = db.Set<ArchiveJob>().Any(row => row.Status == ArchiveJobStatus.Running && row.Kind == ArchiveJobKind.Backfill);
            var job = EligibleTelegramReadJobs(db, scope, now)
                .Where(row => row.Kind == ArchiveJobKind.Reconciliation || row.Kind == ArchiveJobKind.Backfill && !backfillRunning)
                .Include(row => row.Peer).Include(row => row.Cursor).OrderBy(row => row.Id).FirstOrDefault();
            if (job is null)
                return null;

            var attempt = StartClaim(db, job, authority);
            return new(authority, job.Id.Value, attempt.Id.Value,
                new(new TelegramPeer(job.Peer.Kind, job.Peer.SourceId.Value), job.Cursor?.NextBefore ?? 0, job.Cursor?.UpperBound ?? 0),
                job.Kind == ArchiveJobKind.Backfill);
        }, claimed =>
        {
            if (claimed is not null)
                TrackClaim(scope, claimed.Attempt);
        });
    }

    private static IQueryable<ArchiveJob> EligibleTelegramReadJobs(ArchiveDbContext db, AccountArchive scope, long now) =>
        db.InAccount<ArchiveJob>(scope).Where(row => row.Peer.Selected &&
            (row.Status == ArchiveJobStatus.Ready || row.EligibleAt <= now &&
                (row.Status == ArchiveJobStatus.RetryScheduled || row.Status == ArchiveJobStatus.Waiting &&
                    (row.Condition == ArchiveJobCondition.Offline || row.Condition == ArchiveJobCondition.Telegram ||
                     row.Condition == ArchiveJobCondition.Authorization))));

    public bool TryCommitTelegramHistory(TelegramHistoryClaim claim, TelegramHistoryPage page)
    {
        ValidateHistoryPage(claim.Request, page);
        return _database.Write(db =>
        {
            var lease = HistoryJob(db, claim);
            if (lease is not { } owned)
                return false;
            var scope = claim.Authority.Scope;
            var job = owned.Job;
            var inputs = page.Profile is { } profile
                ? page.Inputs.Insert(0, new PeerProfileObservation(page.Request.Peer, profile)) : page.Inputs;
            if (!page.Topics.IsDefaultOrEmpty)
                inputs = inputs.InsertRange(0, page.Topics.Select(topic => new ForumTopicObservation(page.Request.Peer, topic)));
            if (page.Roster is { } roster)
                inputs = inputs.Add(roster);
            long now = CaptureTime;
            var affected = new HashSet<PeerId>();
            bool archiveChanged = page.Avatar is { } avatar && RecordPeerPhoto(db, scope, job.PeerId, avatar, now);
            if (archiveChanged)
                affected.Add(job.PeerId);
            if (!inputs.IsEmpty)
            {
                var record = RecordBatch(db, claim.Authority, new(Guid.NewGuid()), null, now,
                    claim.Backfill ? ReaderProvenance.Backfill : ReaderProvenance.Reconciliation, inputs);
                if (record.Ambiguous)
                {
                    RecordCoverage(db, scope, record.Id, CaptureCoverage.Ambiguous, now, recoverHistory: claim.Backfill);
                    affected.Add(job.PeerId);
                }
                affected.UnionWith(record.ChangedChats);
                archiveChanged |= record.Changed || record.Ambiguous;
            }
            if (archiveChanged)
                Notify(db, scope, ArchiveResource.Archive, affected);

            var cursor = JobCursor(db, job) ?? db.Add(new BackfillCursor
            {
                WorkspaceId = job.WorkspaceId, AccountId = job.AccountId, JobId = job.Id,
            }).Entity;
            cursor.NextBefore = page.NextBefore;
            cursor.UpperBound = page.UpperBound;
            bool complete = page.NextBefore == 0 || job.HistoryPageLimit is { } pageLimit && job.Progress + 1 >= pageLimit;
            if (complete && claim.Backfill)
                db.InAccount<Peer>(scope).Single(peer => peer.Id == job.PeerId).InitialBackfillComplete = true;
            FinishSuccessfulClaim(job, owned.Attempt, complete, now);
            if (!complete)
                db.Remove(owned.Attempt);
            job.Failures = 0;
            if (!complete)
            {
                job.Episode++;
                job.Progress++;
            }
            Notify(db, scope, ArchiveResource.Work);
            return true;
        });
    }

    public void RetryTelegramHistory(TelegramHistoryClaim claim, DateTimeOffset retryAt, ArchiveJobCondition? condition = null) => Write(db =>
    {
        if (HistoryJob(db, claim) is not { } owned)
            return;
        FailClaim(owned.Job, owned.Attempt, condition, retryAt);
        Notify(db, claim.Authority.Scope, ArchiveResource.Work);
    });

    private (ArchiveJob Job, JobAttempt Attempt)? HistoryJob(ArchiveDbContext db, TelegramHistoryClaim claim)
    {
        var match = OwnedJob(db, claim.Authority, claim.Job, claim.Attempt);
        if (match is not { } owned ||
            owned.Job.Kind != (claim.Backfill ? ArchiveJobKind.Backfill : ArchiveJobKind.Reconciliation))
            return null;
        var cursor = JobCursor(db, owned.Job);
        if ((cursor?.NextBefore ?? 0) != claim.Request.Before || (cursor?.UpperBound ?? 0) != claim.Request.UpperBound)
            return null;
        var kind = claim.Request.Peer.Kind;
        var source = new SourcePeerId(claim.Request.Peer.Id);
        return db.InAccount<Peer>(claim.Authority.Scope)
            .Any(row => row.Id == owned.Job.PeerId && row.Kind == kind && row.SourceId == source) ? match : null;
    }

    private static BackfillCursor? JobCursor(ArchiveDbContext db, ArchiveJob job) =>
        db.InAccount<BackfillCursor>(Scope(job)).SingleOrDefault(row => row.JobId == job.Id);

    private static void FailClaim(ArchiveJob job, JobAttempt attempt, ArchiveJobCondition? condition, DateTimeOffset? retryAt,
        ReadOnlySpan<int> retryDelays = default)
    {
        if (retryDelays.IsEmpty)
            retryDelays = RetryDelays;
        long now = Now;
        bool attention = job.Failures >= retryDelays.Length;
        var (outcome, status, eligible) = condition switch
        {
            ArchiveJobCondition.HistoricalBytes or ArchiveJobCondition.SourceSizeLimit =>
                (AttemptOutcome.Unavailable, ArchiveJobStatus.SourceUnavailable, 0L),
            ArchiveJobCondition.IntegrityRepair or ArchiveJobCondition.StagedOriginalDamaged =>
                (AttemptOutcome.Damaged, ArchiveJobStatus.NeedsAttention, 0L),
            { } => (AttemptOutcome.Waiting, ArchiveJobStatus.Waiting, retryAt?.ToUnixTimeSeconds() ?? now + ClaimSeconds),
            _ when attention => (AttemptOutcome.Failed, ArchiveJobStatus.NeedsAttention, 0L),
            _ => (AttemptOutcome.Failed, ArchiveJobStatus.RetryScheduled,
                Math.Max(RetryAt(now, retryDelays[job.Failures]), retryAt?.ToUnixTimeSeconds() ?? 0)),
        };
        if (condition is null)
            job.Failures = Math.Min(job.Failures + 1, retryDelays.Length + 1);
        FinishClaim(job, attempt, outcome, status, condition, eligible);
    }

    public IReadOnlyList<ArchiveJobView> ReadArchiveJobs(long workspace, long? account, long after) =>
        ReadArchiveJobs(workspace, ArchiveDbContext.LocalUser.Value, new ArchiveWorkQuery(account, after));

    public IReadOnlyList<ArchiveJobView> ReadArchiveJobs(long workspace, long applicationUser, ArchiveWorkQuery query) =>
        _database.Read(db => JobPage(db, WorkspaceKey(workspace), new(applicationUser), query));

    public ArchiveWorkSnapshot ReadWorkSnapshot(long workspace, long applicationUser, ArchiveWorkQuery query) =>
        _database.Read(db =>
        {
            var key = WorkspaceKey(workspace);
            return new ArchiveWorkSnapshot(JobPage(db, key, new(applicationUser), query), Cursor(db, key));
        });

    private static IReadOnlyList<ArchiveJobView> JobPage(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user,
        ArchiveWorkQuery query)
    {
        if (query.Account is <= 0 || query.After < 0)
            throw new ArgumentException("Invalid archive work page.");
        var start = new ArchiveJobId(query.After);
        var grants = AccountGrants(db, workspace, user);
        var media = db.InWorkspace<MediaAcquisition>(workspace).Where(row =>
            row.Phase == MediaRecoveryPhase.Available && !row.Damaged &&
            grants.Any(grant => grant.AccountId == row.AccountId));
        var jobs = db.InWorkspace<ArchiveJob>(workspace).Where(row => row.Id > start && grants.Any(grant => grant.AccountId == row.AccountId));
        if (query.Account is { } account)
        {
            var key = new TelegramAccountId(account);
            jobs = jobs.Where(row => row.AccountId == key);
            media = media.Where(row => row.AccountId == key);
        }
        if (query.DownloadedOnly)
        {
            if (query.After > 0)
                media = media.Where(row => row.JobId < start);
            return ReadCompletedMedia(db, workspace, media, newestFirst: true);
        }

        media = media.Where(row => row.JobId > start);
        if (!query.IncludeFinished)
            jobs = jobs.Where(row => row.Status != ArchiveJobStatus.Complete && row.Status != ArchiveJobStatus.Cancelled);
        else
            jobs = jobs.Where(job => job.Kind != ArchiveJobKind.Media || job.Status != ArchiveJobStatus.Complete ||
                !media.Any(original => original.AccountId == job.AccountId && original.JobId == job.Id));

        var active = jobs.OrderBy(row => row.Id).Take(100).Select(row => new
        {
            row.Id, row.AccountId, row.Account.Name, row.Kind, row.Status, row.Condition, row.Progress, row.Failures,
            row.EligibleAt, row.LastSuccessAt, row.Account.Control.SourceEnabled, row.Account.Control.Paused, row.Peer.Selected,
            Original = row.Media != null && row.Media.Acquisition != null &&
                row.Media.Acquisition.Phase == MediaRecoveryPhase.Available && !row.Media.Acquisition.Damaged
                ? (MediaRevisionId?)row.Media.Id : null,
            Preview = row.Media == null || row.Media.Acquisition == null ? null : row.Media.Acquisition.Preview,
            FileName = row.Media == null ? null : row.Media.FileName,
            ExpectedBytes = row.Media == null ? null : row.Media.Length,
        }).AsEnumerable().Select(row =>
        {
            var status = row.Status;
            var condition = row.Condition;
            if (row.Kind != ArchiveJobKind.Projection && status is ArchiveJobStatus.Ready or ArchiveJobStatus.RetryScheduled or ArchiveJobStatus.Waiting)
            {
                if (row.Paused || !row.Selected)
                    status = ArchiveJobStatus.Paused;
                else if (!row.SourceEnabled && condition is null)
                    (status, condition) = (ArchiveJobStatus.Waiting, ArchiveJobCondition.Authorization);
            }

            long? total = row.Kind == ArchiveJobKind.Media ? row.Original is not null ? row.Progress : row.ExpectedBytes : null;
            return new ArchiveJobView(row.Id.Value, row.AccountId.Value, row.Name, row.Kind, status, condition, row.Progress,
                row.Failures, row.EligibleAt,
                row.Original is { } original ? new WorkOriginal(original.Value, row.Preview?.Mime(), row.FileName) : null,
                total >= row.Progress ? total : null, row.LastSuccessAt);
        }).ToArray();
        if (!query.IncludeFinished)
            return active;

        var available = ReadCompletedMedia(db, workspace, media, newestFirst: false);
        return active.Concat(available).OrderBy(row => row.Id).Take(100).ToArray();
    }

    private static ArchiveJobView[] ReadCompletedMedia(ArchiveDbContext db, WorkspaceId workspace,
        IQueryable<MediaAcquisition> media, bool newestFirst)
    {
        var rows = from original in media
            join owner in db.InWorkspace<TelegramAccount>(workspace) on original.AccountId equals owner.AccountId
            join revision in db.InWorkspace<MediaRevision>(workspace)
                on new { original.AccountId, Id = original.MediaId } equals new { revision.AccountId, revision.Id }
            select new { original.JobId, original.AccountId, owner.Name, original.MediaId, original.Received,
                original.AvailableAt, original.Preview, revision.FileName };
        var ordered = newestFirst ? rows.OrderByDescending(row => row.JobId) : rows.OrderBy(row => row.JobId);
        return ordered.Take(100).AsEnumerable().Select(row => new ArchiveJobView(row.JobId.Value, row.AccountId.Value,
            row.Name, ArchiveJobKind.Media, ArchiveJobStatus.Complete, null, row.Received, 0, 0,
            new WorkOriginal(row.MediaId.Value, row.Preview?.Mime(), row.FileName), row.Received, row.AvailableAt)).ToArray();
    }

    public RetryArchiveJob RetryJob(long workspace, long job) => _database.Write(db =>
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(job);
        var id = new ArchiveJobId(job);
        var row = VisibleJobs(db, WorkspaceKey(workspace)).Include(jobRow => jobRow.Account).ThenInclude(account => account.Control)
            .Include(jobRow => jobRow.Peer).Include(jobRow => jobRow.Media).ThenInclude(media => media!.Acquisition)
            .SingleOrDefault(jobRow => jobRow.Id == id);
        if (row is null)
            return RetryArchiveJob.Missing;
        if (row.Status is not (ArchiveJobStatus.NeedsAttention or ArchiveJobStatus.SourceUnavailable) ||
            row.Condition is ArchiveJobCondition.IntegrityRepair or ArchiveJobCondition.OriginalMissing or
                ArchiveJobCondition.SourceRevisionUnavailable ||
            row.Kind != ArchiveJobKind.Projection && !CanRun(row))
            return RetryArchiveJob.Blocked;
        if (row.Condition == ArchiveJobCondition.StagedOriginalDamaged && !RestartDamagedStagedOriginal(db, row))
            return RetryArchiveJob.Blocked;
        (row.Status, row.Failures, row.Condition, row.EligibleAt, row.AttemptId) = (ArchiveJobStatus.Ready, 0, null, 0, null);
        row.Episode++;
        if (row.Media?.Acquisition is { } original)
        {
            original.SourceFailures = 0;
            RecordMediaOutcome(original, null);
            Notify(db, Scope(row), ArchiveResource.Archive, [row.PeerId]);
        }
        Notify(db, Scope(row), ArchiveResource.Work);
        return RetryArchiveJob.Accepted;
    });

    private static bool CanRun(ArchiveJob job) => job.Account.Control.SourceEnabled && !job.Account.Control.Paused && job.Peer.Selected;

    private static IQueryable<ArchiveJob> VisibleJobs(ArchiveDbContext db, WorkspaceId workspace)
    {
        var grants = LocalGrants(db, workspace);
        return db.InWorkspace<ArchiveJob>(workspace).Where(job => grants.Any(row => row.AccountId == job.AccountId));
    }

    private static void ValidateHistoryPage(TelegramHistoryRequest expected, TelegramHistoryPage page)
    {
        if (page.Request != expected || page.Inputs.IsDefault || page.Inputs.Length > TelegramHistoryLimits.PageSize ||
            page.UpperBound < 0 || expected.UpperBound != 0 && page.UpperBound != expected.UpperBound ||
            page.NextBefore < 0 || page.NextBefore > page.UpperBound ||
            (page.NextBefore == 0) != page.Inputs.IsEmpty ||
            page.Profile is { } profile && (expected.Before != 0 || !profile.IsValid) ||
            page.Avatar is { } avatar && (expected.Before != 0 || !ValidPeerPhoto(avatar)) ||
            page.Roster is { } roster && (expected.Before != 0 || roster.Peer != expected.Peer || !GroupProfileCapture.ValidRoster(roster)) ||
            !page.Topics.IsDefaultOrEmpty && (expected.Peer.Kind != TelegramPeerKind.Channel ||
                page.Topics.Length > TelegramHistoryLimits.PageSize || page.Topics.Any(topic => !topic.IsValid)) ||
            page.NextBefore != 0 && expected.Before != 0 && page.NextBefore >= expected.Before)
            throw new InvalidDataException("Invalid Telegram history continuation.");
        foreach (var input in page.Inputs)
        {
            if (input is MessageObservation { Transition: null } observation && observation.Peer == expected.Peer &&
                observation.MessageId > 0 && observation.MessageId <= page.UpperBound &&
                (expected.Before == 0 || observation.MessageId < expected.Before) ||
                input is UnresolvedCapture unresolved && unresolved.Peer == expected.Peer)
                continue;
            throw new InvalidDataException("A Telegram history entry does not belong to its requested page.");
        }
    }
}
