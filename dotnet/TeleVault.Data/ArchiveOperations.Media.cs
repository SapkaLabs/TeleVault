using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const long ReserveBytes = ArchiveStorageFacts.VolumeReserve;
    private const long ResumeMargin = 128L * 1024 * 1024;
    private static readonly int[] MediaTimeoutRetryDelays = [60, 300, 900, 3600];

    public ArchiveMediaTransfer? TryClaimMediaTransfer(LiveCaptureAuthority authority, long freeBytes) =>
        ClaimMediaTransfer(authority, freeBytes, null, null).Transfer;

    public MediaClaimResult ClaimMediaTransfer(LiveCaptureAuthority authority, long freeBytes,
        MediaChatTarget? checkedChat, Func<TelegramPeer, TelegramChatReadAccess>? readAccess)
    {
        var scope = authority.Scope;
        return _database.Write<MediaClaimResult>(db =>
        {
            if (!HasAuthority(db, authority))
                return default;
            long now = Now;
            RecoverInterrupted(db, scope, now);
            if (!HasClaimSlot(db, scope, media: true))
                return default;

            var job = EligibleMediaClaims(db, scope, now).Include(row => row.Peer)
                .Include(row => row.Media).ThenInclude(row => row!.Observation).ThenInclude(row => row.Message)
                .Include(row => row.Media).ThenInclude(row => row!.Acquisition).ThenInclude(row => row!.Blob)
                .FirstOrDefault();
            if (job is null)
                return default;
            var media = job.Media!;
            var acquisition = media.Acquisition;
            if (acquisition is null && media.PriorIdenticalRevisionId is { } previous)
            {
                var prior = db.InAccount<MediaAcquisition>(scope).SingleOrDefault(row => row.MediaId == previous);
                if (InheritMediaOutcome(db, job, media, prior) is { } inherited)
                {
                    acquisition = inherited;
                    if (job.Status != ArchiveJobStatus.Ready)
                    {
                        Notify(db, scope, ArchiveResource.Archive, [job.PeerId]);
                        Notify(db, scope, ArchiveResource.Work);
                        return new(null, Parked: true);
                    }
                }
            }
            long received = acquisition?.Received ?? 0;
            var phase = acquisition?.Phase ?? MediaRecoveryPhase.Receiving;
            var peer = new TelegramPeer(job.Peer.Kind, job.Peer.SourceId.Value);
            if (MayReadTelegram(media.Kind, phase) && readAccess is not null)
            {
                if (checkedChat is null || checkedChat.Chat != job.PeerId.Value || checkedChat.Peer != peer)
                    return default;
                if (readAccess(peer) == TelegramChatReadAccess.Denied)
                {
                    acquisition ??= CreateMediaAcquisition(db, job, media.Id);
                    RecordMediaOutcome(acquisition, ArchiveJobCondition.WaitingForChatAccess, job.PeerId);
                    (job.Status, job.Condition, job.EligibleAt) =
                        (ArchiveJobStatus.Waiting, ArchiveJobCondition.WaitingForChatAccess, 0);
                    Notify(db, scope, ArchiveResource.Archive, [job.PeerId]);
                    Notify(db, scope, ArchiveResource.Work);
                    return new(null, Parked: true);
                }
            }
            long reserve = RequiredBytes(phase, received, media.Length);
            long margin = ReserveBytes + (StorageWaiting(job) ? ResumeMargin : 0);
            if (!Fits(db, job.Id, freeBytes, margin, reserve))
            {
                job.Status = ArchiveJobStatus.Waiting;
                job.Condition = ArchiveJobCondition.StoragePressure;
                job.EligibleAt = now + ClaimSeconds;
                Notify(db, scope, ArchiveResource.Work);
                return default;
            }

            acquisition ??= CreateMediaAcquisition(db, job, media.Id);
            acquisition.Reserved = reserve;

            var attempt = StartClaim(db, job, authority);
            var reference = acquisition.RefreshedLocator ?? media.ProtectedLocator!;
            var peers = db.InAccount<SourceCheckpoint>(scope).Select(row => row.ProtectedPeers).SingleOrDefault();
            var source = new TelegramOriginalRequest(peer,
                checked((int)media.Observation.Message.SourceId.Value), media.Kind, media.SourceId!.Value.Value, media.Length,
                ImmutableArray.Create(reference), peers is null ? [] : ImmutableArray.Create(peers));
            MediaChunk? verification = null;
            if ((phase is MediaRecoveryPhase.VerifyStage or MediaRecoveryPhase.VerifyPublished) && acquisition.Checked < received)
            {
                verification = db.InAccount<VerifiedChunk>(scope).SingleOrDefault(row =>
                    row.BlobId == acquisition.BlobId && row.Offset == acquisition.Checked)?.ToChunk();
                if (verification is null || verification.Length > received - acquisition.Checked)
                    throw new InvalidDataException("The original's verification range is missing or invalid.");
            }
            return new(new ArchiveMediaTransfer(new MediaPublication(scope, media.Id, job.Id.Value, attempt.Id.Value, _owner.Value.ToString("N"),
                    authority.Generation, authority.PolicyRevision, authority.ControlRevision),
                authority, phase, new(acquisition.Blob.StorageKey, received, ImmutableArray.Create(acquisition.Digest)),
                acquisition.Checked, verification, source));
        }, result =>
        {
            if (result.Transfer is { } transfer)
                TrackClaim(scope, transfer.Claim.AttemptId);
        });
    }

    private static IQueryable<ArchiveJob> EligibleMediaClaims(ArchiveDbContext db, AccountArchive scope, long now)
    {
        var jobs = db.InAccount<ArchiveJob>(scope).Where(row => row.Kind == ArchiveJobKind.Media);
        return ScheduledMediaJobs(jobs).Where(row => (row.Status == ArchiveJobStatus.Ready || row.EligibleAt <= now) &&
            (row.Media!.PriorIdenticalRevisionId == null || row.Media.Acquisition != null || !jobs.Any(prior =>
                prior.MediaId == row.Media.PriorIdenticalRevisionId &&
                (prior.Status == ArchiveJobStatus.Ready || prior.Status == ArchiveJobStatus.Running ||
                 prior.Status == ArchiveJobStatus.RetryScheduled || prior.Status == ArchiveJobStatus.Waiting))) &&
            !MediaCooldowns(jobs, now).Any())
            .OrderBy(row => row.Id);
    }

    private static IQueryable<ArchiveJob> MediaCooldowns(IQueryable<ArchiveJob> jobs, long now) =>
        jobs.Where(blocker => blocker.Status == ArchiveJobStatus.Waiting && blocker.EligibleAt > now &&
            (blocker.Condition == ArchiveJobCondition.Telegram || blocker.Condition == ArchiveJobCondition.Offline));

    private static bool MayReadTelegram(CapturedMediaKind kind, MediaRecoveryPhase phase) =>
        phase == MediaRecoveryPhase.Receiving && kind != CapturedMediaKind.CustomEmoji;

    private static MediaAcquisition CreateMediaAcquisition(ArchiveDbContext db, ArchiveJob job, MediaRevisionId revision)
    {
        var blob = new Blob
        {
            WorkspaceId = job.WorkspaceId, AccountId = job.AccountId, Id = new(db.AllocateId()),
            StorageKey = MediaObjectKey.Create(),
        };
        return db.Add(new MediaAcquisition
        {
            WorkspaceId = job.WorkspaceId, AccountId = job.AccountId,
            JobId = job.Id, MediaId = revision, BlobId = blob.Id, Blob = blob,
        }).Entity;
    }

    private static IQueryable<ArchiveJob> ScheduledMediaJobs(IQueryable<ArchiveJob> mediaJobs) =>
        mediaJobs.Where(row => row.Peer.Selected &&
            row.Media != null && row.Media.SourceId != null && row.Media.ProtectedLocator != null &&
            (row.Media.Acquisition == null || !row.Media.Acquisition.Damaged &&
                row.Media.Acquisition.Phase != MediaRecoveryPhase.Available) &&
            (row.Status == ArchiveJobStatus.Ready || row.Status == ArchiveJobStatus.RetryScheduled ||
                row.Status == ArchiveJobStatus.Waiting &&
                row.Condition >= ArchiveJobCondition.Offline && row.Condition <= ArchiveJobCondition.Authorization));

    public RetryArchiveJob RecheckMediaStorage(long workspace, long job, long freeBytes) => _database.Write(db =>
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(job);
        var id = new ArchiveJobId(job);
        var row = VisibleJobs(db, WorkspaceKey(workspace))
            .Include(row => row.Account).ThenInclude(row => row.Control).Include(row => row.Peer)
            .Include(row => row.Media).ThenInclude(row => row!.Acquisition)
            .SingleOrDefault(row => row.Id == id && row.Kind == ArchiveJobKind.Media);
        if (row is null)
            return RetryArchiveJob.Missing;
        if (!StorageWaiting(row) || !CanRun(row))
            return RetryArchiveJob.Blocked;
        var current = row.Media?.Acquisition;
        long needed = RequiredBytes(current?.Phase ?? MediaRecoveryPhase.Receiving, current?.Received ?? 0, row.Media?.Length);
        if (!Fits(db, id, freeBytes, ReserveBytes + ResumeMargin, needed))
            return RetryArchiveJob.Blocked;
        (row.Status, row.Condition, row.EligibleAt) = (ArchiveJobStatus.Ready, null, 0);
        Notify(db, Scope(row), ArchiveResource.Work);
        return RetryArchiveJob.Accepted;
    });

    private static bool StorageWaiting(ArchiveJob job) => job.Status == ArchiveJobStatus.Waiting &&
        job.Condition is ArchiveJobCondition.StoragePressure or ArchiveJobCondition.StorageMissing;

    private static long RequiredBytes(MediaRecoveryPhase phase, long received, long? length) =>
        phase != MediaRecoveryPhase.Receiving ? 0 : length is { } total ? Math.Max(0, total - received) : MediaChunk.MaximumLength;

    private static bool Fits(ArchiveDbContext db, ArchiveJobId job, long free, long margin, long required)
    {
        if (free < margin || required > free - margin)
            return false;
        long others = db.Set<MediaAcquisition>().Where(row => row.JobId != job && row.Reserved > 0).Sum(row => row.Reserved);
        return others <= free - margin - required;
    }

    public bool TryCommitMediaChunk(ArchiveMediaTransfer transfer, MediaChunk? chunk, bool complete, ImmutableArray<byte> reference,
        OriginalPreviewType? preview = null, string? displayAlt = null)
    {
        if (transfer.Phase != MediaRecoveryPhase.Receiving || !complete && chunk is null || reference.IsDefaultOrEmpty ||
            chunk is not null && chunk.Offset != transfer.Prefix.Length)
            throw new InvalidDataException("Invalid original transfer progress.");
        long length = checked(transfer.Prefix.Length + (chunk?.Length ?? 0));
        if (transfer.Source.Length is { } expected && (length > expected || complete != (length == expected)))
            throw new InvalidDataException("The original transfer stopped at the wrong length.");
        var digest = chunk is null ? transfer.Prefix.Digest : MediaManifest.AppendDigest(transfer.Prefix.Digest, chunk);

        return _database.Write(db =>
        {
            if (OwnedMedia(db, transfer) is not { } lease)
                return false;
            var original = lease.Original;
            if (chunk is not null)
                db.Add(new VerifiedChunk
                {
                    WorkspaceId = original.WorkspaceId, AccountId = original.AccountId, BlobId = original.BlobId,
                    Offset = chunk.Offset, Length = chunk.Length, Digest = chunk.Sha256.ToArray(),
                });
            original.Received = length;
            original.Checked = 0;
            original.Digest = digest.ToArray();
            original.Reserved = 0;
            RecordMediaOutcome(original, null);
            original.Phase = complete ? MediaRecoveryPhase.VerifyStage : MediaRecoveryPhase.Receiving;
            original.RefreshedLocator = reference.ToArray();
            original.Preview ??= preview;
            if (transfer.Source.Kind == CapturedMediaKind.CustomEmoji && displayAlt is { Length: > 0 and <= 32 } &&
                !displayAlt.Any(char.IsControl))
                original.DisplayAlt ??= displayAlt;
            lease.Job.Progress = length;
            AdvanceMedia(db, lease, false);
            return true;
        });
    }

    public bool TryCommitMediaVerification(ArchiveMediaTransfer transfer)
    {
        long verified = checked(transfer.Checked + (transfer.VerificationChunk?.Length ?? 0));
        if (verified > transfer.Prefix.Length)
            throw new InvalidDataException("The original verification exceeded its length.");
        bool complete = verified == transfer.Prefix.Length;
        var phase = transfer.Phase switch
        {
            MediaRecoveryPhase.VerifyStage when complete => MediaRecoveryPhase.Publish,
            MediaRecoveryPhase.Publish => MediaRecoveryPhase.VerifyPublished,
            MediaRecoveryPhase.VerifyPublished when complete => MediaRecoveryPhase.Available,
            MediaRecoveryPhase.VerifyStage or MediaRecoveryPhase.VerifyPublished => transfer.Phase,
            _ => throw new InvalidOperationException("Unexpected original verification phase."),
        };
        return _database.Write(db =>
        {
            if (OwnedMedia(db, transfer) is not { } lease)
                return phase == MediaRecoveryPhase.Available &&
                    AlreadyPublished(db, transfer.Claim, transfer.Prefix.Key, transfer.Prefix.Length, transfer.Prefix.Digest);
            lease.Original.Phase = phase;
            lease.Original.Checked = transfer.Phase == MediaRecoveryPhase.Publish ? 0 : verified;
            AdvanceMedia(db, lease, phase == MediaRecoveryPhase.Available);
            if (phase == MediaRecoveryPhase.Available)
                Notify(db, transfer.Claim.Scope, ArchiveResource.Archive, [lease.Job.PeerId]);
            return true;
        });
    }

    public void DeferMediaTransfer(ArchiveMediaTransfer transfer, ArchiveJobCondition? condition, DateTimeOffset? retryAt = null) =>
        FinishMediaFailure(transfer, condition, retryAt);

    public DateTimeOffset? DeferTimedOutMediaTransfer(ArchiveMediaTransfer transfer, DateTimeOffset retryAt) =>
        FinishMediaFailure(transfer, ArchiveJobCondition.AmbiguousMediaFailure, retryAt);

    private DateTimeOffset? FinishMediaFailure(ArchiveMediaTransfer transfer, ArchiveJobCondition? condition, DateTimeOffset? retryAt) =>
        _database.Write<DateTimeOffset?>(db =>
        {
            if (OwnedMedia(db, transfer) is not { } lease)
                return null;
            lease.Original.Reserved = 0;
            if (condition == ArchiveJobCondition.Telegram && retryAt is { } until && until.Ticks % TimeSpan.TicksPerSecond != 0)
                retryAt = until.AddSeconds(1);
            switch (condition)
            {
                case ArchiveJobCondition.AmbiguousMediaFailure:
                    lease.Job.Failures = lease.Original.SourceFailures;
                    FailClaim(lease.Job, lease.Attempt, null, retryAt, MediaTimeoutRetryDelays);
                    lease.Original.SourceFailures = lease.Job.Failures;
                    lease.Job.Condition = lease.Job.Status == ArchiveJobStatus.NeedsAttention
                        ? ArchiveJobCondition.AutomaticRetriesStopped : ArchiveJobCondition.AmbiguousMediaFailure;
                    RecordMediaOutcome(lease.Original, lease.Job.Condition);
                    break;
                case ArchiveJobCondition.WaitingForChatAccess:
                    RecordMediaOutcome(lease.Original, condition, lease.Job.PeerId);
                    FinishClaim(lease.Job, lease.Attempt, AttemptOutcome.Waiting, ArchiveJobStatus.Waiting, condition);
                    break;
                case ArchiveJobCondition.SourceRevisionUnavailable:
                case ArchiveJobCondition.SourceSizeLimit:
                    RecordMediaOutcome(lease.Original, condition);
                    FinishClaim(lease.Job, lease.Attempt, AttemptOutcome.Unavailable, ArchiveJobStatus.SourceUnavailable, condition);
                    break;
                default:
                    FailClaim(lease.Job, lease.Attempt, condition, retryAt);
                    break;
            }
            Notify(db, transfer.Claim.Scope, ArchiveResource.Archive, [lease.Job.PeerId]);
            Notify(db, transfer.Claim.Scope, ArchiveResource.Work);
            return lease.Job.Status == ArchiveJobStatus.RetryScheduled ? DateTimeOffset.FromUnixTimeSeconds(lease.Job.EligibleAt) : null;
        });

    private void AdvanceMedia(ArchiveDbContext db, MediaLease lease, bool complete)
    {
        long now = CaptureTime;
        FinishSuccessfulClaim(lease.Job, lease.Attempt, complete, now);
        lease.Job.Failures = complete ? 0 : lease.Original.SourceFailures;
        if (complete)
        {
            lease.Original.AvailableAt = now;
            lease.Original.PublishedAttemptId = lease.Attempt.Id;
            lease.Original.PublishedOwner = lease.Attempt.Owner;
            lease.Original.PublishedGeneration = lease.Attempt.Generation;
            lease.Original.PublishedPolicyRevision = lease.Attempt.PolicyRevision;
            lease.Original.PublishedControlRevision = lease.Attempt.ControlRevision;
        }
        else
        {
            lease.Job.Episode++;
            db.Remove(lease.Attempt);
        }
        Notify(db, Scope(lease.Job), ArchiveResource.Work);
    }

    private MediaLease? OwnedMedia(ArchiveDbContext db, ArchiveMediaTransfer transfer)
    {
        var claim = transfer.Claim;
        var authority = transfer.Authority;
        if (claim.Scope != authority.Scope || claim.Generation != authority.Generation ||
            claim.PolicyRevision != authority.PolicyRevision || claim.ControlRevision != authority.ControlRevision ||
            claim.ProcessEpoch != _owner.Value.ToString("N"))
            return null;
        var match = OwnedJob(db, authority, claim.JobId, claim.AttemptId);
        if (match is not { } owned || owned.Job.Kind != ArchiveJobKind.Media || owned.Job.MediaId != claim.Revision)
            return null;
        var original = Acquisition(db, claim.Scope, claim.Revision);
        if (!Matches(original, claim, transfer.Prefix.Key, transfer.Prefix.Length, transfer.Prefix.Digest) ||
            original!.Phase != transfer.Phase || original.Checked != transfer.Checked)
            return null;
        return new(owned.Job, owned.Attempt, original);
    }

    private sealed record MediaLease(ArchiveJob Job, JobAttempt Attempt, MediaAcquisition Original);

    public bool TryAttachPublishedOriginal(MediaPublication claim, MediaManifest manifest) => _database.Write(db =>
    {
        if (AlreadyPublished(db, claim, manifest.Key, manifest.Length, manifest.Digest))
            return true;
        if (!Guid.TryParseExact(claim.ProcessEpoch, "N", out var owner) || owner == _owner.Value ||
            !HasAuthority(db, new(claim.Scope, claim.Generation, claim.PolicyRevision, claim.ControlRevision)))
            return false;
        var original = Acquisition(db, claim.Scope, claim.Revision);
        if (!Matches(original, claim, manifest.Key, manifest.Length, manifest.Digest) ||
            original!.Phase is not (MediaRecoveryPhase.Publish or MediaRecoveryPhase.VerifyPublished))
            return false;
        var job = db.InAccount<ArchiveJob>(claim.Scope).Single(row => row.Id == original.JobId);
        var attempt = PublicationAttempt(db, claim);
        if (attempt is null || attempt.Result is not null || attempt.ExpiresAt <= Now || attempt.Episode != job.Episode ||
            job.Kind != ArchiveJobKind.Media || job.Status != ArchiveJobStatus.Running || job.AttemptId != attempt.Id ||
            !db.InAccount<Peer>(claim.Scope).Any(row => row.Id == job.PeerId && row.Selected))
            return false;
        original.Phase = MediaRecoveryPhase.Available;
        original.Checked = original.Received;
        job.Progress = original.Received;
        AdvanceMedia(db, new(job, attempt, original), true);
        Notify(db, claim.Scope, ArchiveResource.Archive, [job.PeerId]);
        return true;
    });

    private static bool AlreadyPublished(ArchiveDbContext db, MediaPublication claim, MediaObjectKey key,
        long length, ImmutableArray<byte> digest)
    {
        var original = Acquisition(db, claim.Scope, claim.Revision);
        return Matches(original, claim, key, length, digest) && original!.Phase == MediaRecoveryPhase.Available &&
            Guid.TryParseExact(claim.ProcessEpoch, "N", out var owner) && original.PublishedOwner == new JobOwnerId(owner) &&
            original.PublishedAttemptId == new JobAttemptId(claim.AttemptId) &&
            original.PublishedGeneration == new OwnershipGeneration(claim.Generation) &&
            original.PublishedPolicyRevision == new PolicyRevision(claim.PolicyRevision) &&
            original.PublishedControlRevision == new ControlRevision(claim.ControlRevision);
    }

    private static JobAttempt? PublicationAttempt(ArchiveDbContext db, MediaPublication claim)
    {
        if (!Guid.TryParseExact(claim.ProcessEpoch, "N", out var epoch))
            return null;
        var owner = new JobOwnerId(epoch);
        var id = new JobAttemptId(claim.AttemptId);
        var job = new ArchiveJobId(claim.JobId);
        var generation = new OwnershipGeneration(claim.Generation);
        var policy = new PolicyRevision(claim.PolicyRevision);
        var control = new ControlRevision(claim.ControlRevision);
        return db.InAccount<JobAttempt>(claim.Scope).SingleOrDefault(row => row.Id == id && row.JobId == job &&
            row.Owner == owner && row.Generation == generation && row.PolicyRevision == policy && row.ControlRevision == control);
    }

    private static bool Matches(MediaAcquisition? original, MediaPublication claim, MediaObjectKey key, long length, ImmutableArray<byte> digest) =>
        original is not null && original.JobId.Value == claim.JobId && original.Blob.StorageKey == key &&
        original.Received == length && original.Digest.AsSpan().SequenceEqual(digest.AsSpan()) && !original.Damaged;

    private static MediaAcquisition? Acquisition(ArchiveDbContext db, AccountArchive scope, MediaRevisionId revision) =>
        db.InAccount<MediaAcquisition>(scope).Include(row => row.Blob).SingleOrDefault(row => row.MediaId == revision);

    private static IQueryable<MediaAcquisition> Available(ArchiveDbContext db, AccountArchive scope, MediaRevisionId revision,
        bool includeDamaged = false) =>
        db.InAccount<MediaAcquisition>(scope).Where(row => row.MediaId == revision &&
            row.Phase == MediaRecoveryPhase.Available && (includeDamaged || !row.Damaged));

    public MediaManifest? FindAvailableOriginal(AccountArchive scope, MediaRevisionId revision) => _database.Read(db =>
    {
        var original = Available(db, scope, revision).Include(row => row.Blob).SingleOrDefault();
        return original is null ? null : ReadManifest(db, original);
    });

    internal static MediaManifest ReadManifest(ArchiveDbContext db, MediaAcquisition original)
    {
        var chunks = db.InAccount<VerifiedChunk>(Scope(original)).Where(row => row.BlobId == original.BlobId)
            .OrderBy(row => row.Offset).ToList().Select(row => row.ToChunk()).ToImmutableArray();
        var manifest = new MediaManifest(original.Blob.StorageKey, original.Received, chunks);
        if (!manifest.Digest.AsSpan().SequenceEqual(original.Digest))
            throw new InvalidDataException("The archived media manifest checksum does not match its chunk records.");
        return manifest;
    }

    public void MarkOriginalDamaged(AccountArchive scope, MediaRevisionId revision, bool originalMissing = false, ReaderOriginal? expected = null) => Write(db =>
    {
        var originals = Available(db, scope, revision);
        if (expected is not null)
        {
            var digest = expected.Digest.ToArray();
            originals = originals.Where(row => row.Blob.StorageKey == expected.Key && row.Digest == digest && row.Received == expected.Length);
        }
        var original = originals.SingleOrDefault();
        if (original is null)
            return;
        original.Damaged = true;
        var peer = db.InAccount<MediaRevision>(scope).Where(row => row.Id == revision)
            .Select(row => row.Observation.Message.PeerId).Single();
        var job = db.InAccount<ArchiveJob>(scope).SingleOrDefault(row => row.Id == original.JobId);
        RequireOriginalRepair(db, original, peer, originalMissing, job);
        Notify(db, scope, ArchiveResource.Archive, [peer]);
        Notify(db, scope, ArchiveResource.Work);
    });

    public ReaderOriginal? ReadReaderOriginal(AccountArchive scope, MediaRevisionId revision, ReaderAnchor? attachment = null) =>
        _database.Read(db => ReadReaderOriginal(db, scope, revision, attachment));

    private static ReaderOriginal? ReadReaderOriginal(ArchiveDbContext db, AccountArchive scope, MediaRevisionId revision, ReaderAnchor? attachment = null)
    {
        var originals = Available(db, scope, revision);
        var row = (from original in originals
                   join media in InAttachment(db, scope, attachment) on original.MediaId equals media.Id
                   select new { original.Blob.StorageKey, original.Received, original.Digest, original.Preview, media.FileName })
            .SingleOrDefault();
        return row is null ? null : new ReaderOriginal(row.StorageKey, row.Received,
            ImmutableArray.Create(row.Digest), row.Preview, row.FileName);
    }

    private static IQueryable<MediaRevision> InAttachment(ArchiveDbContext db, AccountArchive scope, ReaderAnchor? attachment)
    {
        var revisions = db.InAccount<MediaRevision>(scope);
        if (attachment is not { } anchor)
            return revisions;
        var chat = new PeerId(anchor.Chat);
        var message = new SourceMessageId(anchor.Message);
        return revisions.Where(row => row.Observation.Message.PeerId == chat && row.Observation.Message.SourceId == message);
    }

    public MediaManifest? FindOriginalForRepair(AccountArchive scope, ReaderAnchor attachment, MediaRevisionId revision) =>
        _database.Read(db =>
        {
            var revisions = InAttachment(db, scope, attachment);
            var original = Available(db, scope, revision, includeDamaged: true)
                .Include(row => row.Blob).SingleOrDefault(row => revisions.Any(media => media.Id == row.MediaId));
            return original is null ? null : ReadManifest(db, original);
        });

    public bool RecordOriginalCheck(AccountArchive scope, MediaRevisionId revision, MediaManifest manifest,
        VerifiedDisplayMetadata? verified, bool originalMissing) =>
        _database.Write(db =>
        {
            byte[] digest = manifest.Digest.ToArray();
            var original = Available(db, scope, revision, includeDamaged: true).SingleOrDefault(row =>
                row.Blob.StorageKey == manifest.Key && row.Digest == digest && row.Received == manifest.Length);
            if (original is null)
                return false;
            var job = db.InAccount<ArchiveJob>(scope).SingleOrDefault(row => row.Id == original.JobId);
            if (job?.Status == ArchiveJobStatus.Running)
                return false;
            var peer = db.InAccount<MediaRevision>(scope).Where(row => row.Id == revision)
                .Select(row => row.Observation.Message.PeerId).Single();
            if (verified is null)
                RequireOriginalRepair(db, original, peer, originalMissing, job);
            else
            {
                original.Preview ??= verified.Preview;
                original.VerifiedWidth ??= verified.Width;
                original.VerifiedHeight ??= verified.Height;
                if (original.Damaged)
                    original.AvailableAt = CaptureTime;
                if (job?.Condition is ArchiveJobCondition.IntegrityRepair or ArchiveJobCondition.OriginalMissing)
                {
                    (job.Status, job.Condition, job.EligibleAt, job.AttemptId) =
                        (ArchiveJobStatus.Complete, null, 0, null);
                    job.LastSuccessAt = CaptureTime;
                }
            }
            original.Damaged = verified is null;
            Notify(db, scope, ArchiveResource.Archive, [peer]);
            Notify(db, scope, ArchiveResource.Work);
            return true;
        });

    private static void RequireOriginalRepair(ArchiveDbContext db, MediaAcquisition original, PeerId peer, bool missing,
        ArchiveJob? job)
    {
        job ??= db.Add(new ArchiveJob
        {
            WorkspaceId = original.WorkspaceId, AccountId = original.AccountId, Id = original.JobId,
            Kind = ArchiveJobKind.Media, Target = FormattableString.Invariant($"media:{original.MediaId.Value}"),
            PeerId = peer, MediaId = original.MediaId, Progress = original.Received,
        }).Entity;
        (job.Status, job.Condition, job.EligibleAt, job.AttemptId) =
            (ArchiveJobStatus.NeedsAttention, missing ? ArchiveJobCondition.OriginalMissing : ArchiveJobCondition.IntegrityRepair, 0, null);
    }

    public MediaChunk ReadReaderOriginalChunk(AccountArchive scope, MediaRevisionId revision, ReaderOriginal original, long offset) =>
        _database.Read(db => ReadReaderOriginalChunk(db, scope, revision, original, offset));

    private static MediaChunk ReadReaderOriginalChunk(ArchiveDbContext db, AccountArchive scope, MediaRevisionId revision,
        ReaderOriginal original, long offset)
    {
        var digest = original.Digest.ToArray();
        var originals = Available(db, scope, revision).Where(row => row.Blob.StorageKey == original.Key && row.Digest == digest);
        var row = (from chunk in db.InAccount<VerifiedChunk>(scope)
                   join saved in originals on chunk.BlobId equals saved.BlobId
                   where chunk.Offset <= offset
                   orderby chunk.Offset descending
                   select chunk).FirstOrDefault();
        if (row is null || row.Length > original.Length - row.Offset || offset - row.Offset >= row.Length)
            throw new InvalidDataException("The original's expected chunk does not cover the requested range.");
        return row.ToChunk();
    }
}
