using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public DetailRecoveryReport? ReadDetailRecovery(AccountArchive scope, long chat) => _database.Read(db =>
    {
        RequireChat(db, scope, chat);
        var peer = new PeerId(chat);
        var run = LatestRecovery(db, scope, peer);
        return run is null ? null : RecoveryReport(db, scope, run);
    });

    public DetailRecoveryReport QueueDetailRecovery(AccountArchive scope, long chat, DetailRecoverySelection selection)
    {
        if (chat <= 0 || selection.Before is <= 0)
            throw new ArgumentException("Invalid detail recovery position.");
        return _database.Write(db =>
        {
            RequireChat(db, scope, chat);
            var peer = db.InAccount<Peer>(scope).Single(row => row.Id == new PeerId(chat));
            if (!peer.Selected)
                throw new ArgumentException("Select this chat for capture before recovering details.");
            var prior = LatestRecovery(db, scope, peer.Id);
            if (prior is not null && prior.Job.Status is ArchiveJobStatus.Ready or ArchiveJobStatus.Running or
                ArchiveJobStatus.Waiting or ArchiveJobStatus.RetryScheduled)
                return RecoveryReport(db, scope, prior);

            var media = db.InAccount<MediaRevision>(scope);
            var messages = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer.Id &&
                !row.Observation.Deleted && (row.Observation.EditedAt != null ||
                    row.Observation.Detail == null && media.Any(item => item.ObservationId == row.ObservationId &&
                        item.Kind == CapturedMediaKind.Other && item.SourceId == null)));
            if (selection.Before is { } before)
                messages = messages.Where(row => row.SourceId < new SourceMessageId(before));

            var rows = messages.OrderByDescending(row => row.SourceId).Take(DetailRecoveryRequest.BatchSize + 1)
                .Select(row => new { row.ObservationId, row.SourceId }).ToArray();
            var candidates = rows.Take(DetailRecoveryRequest.BatchSize).ToArray();
            var job = new ArchiveJob
            {
                WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, Id = new(db.AllocateId()), PeerId = peer.Id,
                Kind = ArchiveJobKind.RecoverDetails, Target = Guid.NewGuid().ToString("N"),
                Status = candidates.Length == 0 ? ArchiveJobStatus.Complete : ArchiveJobStatus.Ready,
            };
            var run = new DetailRecoveryRun
            {
                WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, JobId = job.Id, Job = job,
                NextBefore = rows.Length > candidates.Length ? checked((int)candidates[^1].SourceId.Value) : null,
            };
            db.Add(run);
            foreach (var candidate in candidates)
                db.Add(new DetailRecoveryTarget
                {
                    WorkspaceId = peer.WorkspaceId, AccountId = peer.AccountId, JobId = job.Id,
                    ObservationId = candidate.ObservationId,
                });
            Notify(db, scope, ArchiveResource.Work);
            return new(job.Id.Value, job.Status, candidates.Length, run.NextBefore, []);
        });
    }

    public DetailRecoveryClaim? TryClaimDetailRecovery(LiveCaptureAuthority authority)
    {
        var scope = authority.Scope;
        return _database.Write<DetailRecoveryClaim?>(db =>
        {
            if (!HasAuthority(db, authority))
                return null;
            long now = Now;
            RecoverInterrupted(db, scope, now);
            if (!HasClaimSlot(db, scope))
                return null;
            var job = db.InAccount<ArchiveJob>(scope).Where(row => row.Kind == ArchiveJobKind.RecoverDetails &&
                row.Peer.Selected && (row.Status == ArchiveJobStatus.Ready || row.EligibleAt <= now &&
                (row.Status == ArchiveJobStatus.RetryScheduled || row.Status == ArchiveJobStatus.Waiting &&
                 (row.Condition == ArchiveJobCondition.Offline || row.Condition == ArchiveJobCondition.Telegram ||
                  row.Condition == ArchiveJobCondition.Authorization))))
                .Include(row => row.Peer).OrderBy(row => row.Id).FirstOrDefault();
            if (job is null)
                return null;
            var attempt = StartClaim(db, job, authority);
            var messages = RecoveryTargets(db, scope, job.Id).Select(row => row.Observation.Message.SourceId)
                .OrderByDescending(id => id).ToArray().Select(id => checked((int)id.Value));
            return new(authority, job.Id.Value, attempt.Id.Value, new(new(job.Peer.Kind, job.Peer.SourceId.Value), [.. messages]));
        }, claim =>
        {
            if (claim is not null)
                _live[scope] = (new(claim.Attempt), Stopwatch.GetTimestamp());
        });
    }

    public bool TryCommitDetailRecovery(DetailRecoveryClaim claim, IReadOnlyList<MessageObservation> observations) => _database.Write(db =>
    {
        if (OwnedJob(db, claim.Authority, claim.Job, claim.Attempt) is not { Job.Kind: ArchiveJobKind.RecoverDetails } owned)
            return false;
        var scope = claim.Authority.Scope;
        var ids = claim.Request.Messages.ToHashSet();
        if (observations.Count > ids.Count || observations.Any(row => row.Peer != claim.Request.Peer ||
            row.State is not PresentMessage || !ids.Contains(row.MessageId)) ||
            observations.Select(row => row.MessageId).Distinct().Count() != observations.Count)
            throw new InvalidDataException("Unexpected Telegram detail recovery data.");
        var current = observations.ToDictionary(row => (long)row.MessageId, row => (PresentMessage)row.State);
        var targets = RecoveryTargets(db, scope, owned.Job.Id).Include(row => row.Observation)
            .ThenInclude(row => row.Message).ThenInclude(row => row.Current).ToArray();
        long now = CaptureTime;
        bool recovered = false;
        foreach (var target in targets)
        {
            var observation = target.Observation;
            target.CheckedAt = now;
            if (observation.Message.Current?.ObservationId != target.ObservationId)
                target.Outcome = DetailRecoveryOutcome.SourceChanged;
            else if (!current.TryGetValue(observation.Message.SourceId.Value, out var latest))
                target.Outcome = DetailRecoveryOutcome.Unavailable;
            else if (latest.Body != observation.Body || latest.SentAt != observation.SentAt || latest.EditedAt != observation.EditedAt)
                target.Outcome = DetailRecoveryOutcome.SourceChanged;
            else if (observation.Detail is null && RecoveredDetail(latest.Detail) is { } detail)
            {
                target.Outcome = DetailRecoveryOutcome.Recovered;
                target.Detail = ArchivedDetailJson.Write(detail);
                recovered = true;
            }
            else
                target.Outcome = observation.EditedAt.HasValue ? DetailRecoveryOutcome.EditUnverified : DetailRecoveryOutcome.NoAdditionalDetails;
        }
        FinishClaim(owned.Job, owned.Attempt, AttemptOutcome.Complete, ArchiveJobStatus.Complete);
        owned.Job.Failures = 0;
        owned.Job.Progress = targets.Length;
        if (recovered)
            Notify(db, scope, ArchiveResource.Archive);
        Notify(db, scope, ArchiveResource.Work);
        return true;
    });

    public void RetryDetailRecovery(DetailRecoveryClaim claim, DateTimeOffset retryAt, ArchiveJobCondition? condition = null) => Write(db =>
    {
        if (OwnedJob(db, claim.Authority, claim.Job, claim.Attempt) is not { Job.Kind: ArchiveJobKind.RecoverDetails } owned)
            return;
        FailClaim(owned.Job, owned.Attempt, condition, retryAt);
        Notify(db, claim.Authority.Scope, ArchiveResource.Work);
    });

    private static ArchivedMessageDetail? RecoveredDetail(ArchivedMessageDetail? detail) => detail switch
    {
        ArchivedMessageDetail.Poll poll when poll.Question is not null || poll.Choices.Count > 0 || poll.Results is not null => poll,
        ArchivedMessageDetail.Location { Latitude: not null, Longitude: not null } point =>
            point with { MapPosition = null, MapPositionAt = null },
        ArchivedMessageDetail.Contact contact when contact.First is not null || contact.Last is not null || contact.Phone is not null => contact,
        _ => null,
    };

    private static DetailRecoveryRun? LatestRecovery(ArchiveDbContext db, AccountArchive scope, PeerId peer) =>
        db.InAccount<DetailRecoveryRun>(scope).Include(row => row.Job).Where(row => row.Job.PeerId == peer)
            .OrderByDescending(row => row.JobId).FirstOrDefault();

    private static IQueryable<DetailRecoveryTarget> RecoveryTargets(ArchiveDbContext db, AccountArchive scope, ArchiveJobId job) =>
        db.InAccount<DetailRecoveryTarget>(scope).Where(row => row.JobId == job);

    private static DetailRecoveryReport RecoveryReport(ArchiveDbContext db, AccountArchive scope, DetailRecoveryRun run)
    {
        var rows = RecoveryTargets(db, scope, run.JobId).OrderByDescending(row => row.Observation.Message.SourceId)
            .Select(row => new { row.Observation.Message.SourceId, row.Outcome }).ToArray();
        return new(run.JobId.Value, run.Job.Status, rows.Length, run.NextBefore,
            rows.Where(row => row.Outcome.HasValue).Select(row => new DetailRecoveryItem(row.SourceId.Value, row.Outcome!.Value)).ToArray());
    }

    private static IQueryable<DetailRecoveryTarget> RecoveredDetails(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<DetailRecoveryTarget>(scope).Where(row => row.Outcome == DetailRecoveryOutcome.Recovered);
}
