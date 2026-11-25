using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const string ChatPhotoChangeDetail = "{\"kind\":\"service\",\"event\":\"photo_changed\"";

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

            var attachments = db.InAccount<MediaRevision>(scope);
            var placeholders = LegacyPlaceholderAttachments(attachments);
            // Earlier capture stored these cards as protected Telegram evidence without a typed detail or original.
            var legacyEvidence = attachments.Where(item => item.Kind == CapturedMediaKind.Other && item.SourceId == null &&
                item.ProtectedLocator == null && item.ProtectedMetadata != null);
            var recovered = RecoveredDetails(db, scope);
            var photos = LocatedPhotos(db, scope);
            // Use the archive serializer's field names to narrow candidates in SQLite.
            // The source response is compared with typed captured details before anything is saved.
            var messages = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer.Id && !row.Observation.Deleted)
                .Where(row => row.Observation.EditedAt != null ||
                    row.Observation.Detail == null && !recovered.Any(item => item.ObservationId == row.ObservationId) &&
                        (placeholders.Any(item => item.ObservationId == row.ObservationId) ||
                         legacyEvidence.Any(item => item.ObservationId == row.ObservationId)) ||
                    row.Observation.Detail != null && (
                        row.Observation.Detail.StartsWith("{\"kind\":\"poll\"") &&
                            (row.Observation.Detail.Contains("\"question\":null") || row.Observation.Detail.Contains("\"choices\":[]")) ||
                        row.Observation.Detail.StartsWith("{\"kind\":\"location\"") &&
                            (row.Observation.Detail.Contains("\"latitude\":null") || row.Observation.Detail.Contains("\"longitude\":null") ||
                             row.Observation.Detail.Contains("\"address\":null") && !row.Observation.Detail.Contains("\"venue\":null")) ||
                        row.Observation.Detail.StartsWith("{\"kind\":\"contact\"") &&
                            (row.Observation.Detail.Contains("\"phone\":null") ||
                             row.Observation.Detail.Contains("\"first\":null") && row.Observation.Detail.Contains("\"last\":null")) ||
                        row.Observation.Detail.StartsWith(ChatPhotoChangeDetail) && !photos.Any(item => item.ObservationId == row.ObservationId)));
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
        var current = observations.ToDictionary(row => (long)row.MessageId);
        var targets = RecoveryTargets(db, scope, owned.Job.Id).Include(row => row.Observation)
            .ThenInclude(row => row.Message).ThenInclude(row => row.Current).ToArray();
        var previousRecovery = ReadRecoveredDetails(db, scope, targets.Select(row => row.ObservationId).ToArray());
        var photoTargets = targets.Where(row => row.Observation.Detail?.StartsWith(ChatPhotoChangeDetail, StringComparison.Ordinal) == true)
            .Select(row => row.ObservationId).ToArray();
        var withPhoto = photoTargets.Length == 0 ? [] : LocatedPhotos(db, scope).Where(row => photoTargets.Contains(row.ObservationId))
            .Select(row => row.ObservationId).Distinct().ToHashSet();
        var photoRecoveries = ImmutableArray.CreateBuilder<CaptureInput>();
        var verified = new HashSet<ObservationId>();
        long now = CaptureTime;
        bool recovered = false;
        foreach (var target in targets)
        {
            var observation = target.Observation;
            target.CheckedAt = now;
            if (observation.Message.Current?.ObservationId != target.ObservationId)
            {
                target.Outcome = DetailRecoveryOutcome.SourceChanged;
                continue;
            }
            if (!current.TryGetValue(observation.Message.SourceId.Value, out var reply))
            {
                target.Outcome = DetailRecoveryOutcome.Unavailable;
                continue;
            }
            var latest = (PresentMessage)reply.State;
            if (latest.Body != observation.Body || latest.SentAt != observation.SentAt || latest.EditedAt != observation.EditedAt)
                target.Outcome = DetailRecoveryOutcome.SourceChanged;
            else if (observation.Detail?.StartsWith(ChatPhotoChangeDetail, StringComparison.Ordinal) == true && !withPhoto.Contains(observation.Id))
            {
                if (latest.Detail is not ArchivedMessageDetail.Service { Event: ArchivedServiceKind.PhotoChanged } ||
                    !reply.SourceIdentity.AsSpan().SequenceEqual(observation.SourceIdentity))
                {
                    target.Outcome = DetailRecoveryOutcome.SourceChanged;
                    continue;
                }
                if (latest.Media.IsDefaultOrEmpty || latest.Media[0] is not { Kind: CapturedMediaKind.Photo, SourceId: > 0 } photo ||
                    photo.ProtectedLocator.IsDefaultOrEmpty)
                {
                    target.Outcome = DetailRecoveryOutcome.Unavailable;
                    continue;
                }
                var transition = observation is { StreamId: { } stream, Pts: { } pts } ? new SourceTransition(stream.Value, pts) : null;
                photoRecoveries.Add(reply with { Transition = transition, State = latest with { SenderDisplay = observation.SenderDisplay, Media = [photo] } });
                verified.Add(observation.Id);
                target.Outcome = DetailRecoveryOutcome.Recovered;
                recovered = true;
            }
            else if (SupplementDetail(previousRecovery.GetValueOrDefault(observation.Id)?.Detail ??
                ArchivedDetailJson.Read(observation.Detail), latest.Detail) is { } detail)
            {
                target.Outcome = DetailRecoveryOutcome.Recovered;
                target.Detail = ArchivedDetailJson.Write(detail);
                recovered = true;
            }
            else
                target.Outcome = observation.EditedAt.HasValue ? DetailRecoveryOutcome.EditUnverified : DetailRecoveryOutcome.NoAdditionalDetails;
        }
        if (photoRecoveries.Count > 0)
            RecordBatch(db, claim.Authority, new(Guid.NewGuid()), null, now, ReaderProvenance.Reconciliation,
                photoRecoveries.ToImmutable(), verified);
        FinishSuccessfulClaim(owned.Job, owned.Attempt, complete: true, now);
        owned.Job.Failures = 0;
        owned.Job.Progress = targets.Length;
        if (recovered)
            Notify(db, scope, ArchiveResource.Archive, [owned.Job.PeerId]);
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

    private static ArchivedMessageDetail? SupplementDetail(ArchivedMessageDetail? previous, ArchivedMessageDetail? incoming)
    {
        ArchivedMessageDetail? supplemented = (previous, incoming) switch
        {
            (null, ArchivedMessageDetail.Poll poll) when poll.Question is not null || poll.Choices.Count > 0 || poll.Results is not null => poll,
            (null, ArchivedMessageDetail.Location { Latitude: not null, Longitude: not null } point) =>
                point with { MapPosition = null, MapPositionAt = null },
            (null, ArchivedMessageDetail.Contact contact) when contact.First is not null || contact.Last is not null || contact.Phone is not null => contact,
            (ArchivedMessageDetail.Poll saved, ArchivedMessageDetail.Poll latest) => saved with
            {
                Question = saved.Question ?? latest.Question,
                Quiz = saved.Quiz ?? latest.Quiz,
                Closed = saved.Closed ?? latest.Closed,
                Choices = saved.Choices.Count == 0 ? latest.Choices : saved.Choices,
                Results = saved.Results ?? latest.Results,
            },
            (ArchivedMessageDetail.Location saved, ArchivedMessageDetail.Location { Latitude: { } latitude, Longitude: { } longitude } latest)
                when saved.Live == latest.Live && (saved.Latitude is null || saved.Latitude == latitude) &&
                    (saved.Longitude is null || saved.Longitude == longitude) => saved with
            {
                Latitude = latitude, Longitude = longitude,
                AccuracyMeters = saved.AccuracyMeters ?? latest.AccuracyMeters,
                ExpiresAt = saved.ExpiresAt ?? latest.ExpiresAt,
                Venue = saved.Venue ?? latest.Venue,
                Address = saved.Address ?? latest.Address,
            },
            (ArchivedMessageDetail.Contact saved, ArchivedMessageDetail.Contact latest)
                when saved.Phone is null || latest.Phone is null || saved.Phone == latest.Phone => saved with
            {
                First = saved.First ?? latest.First,
                Last = saved.Last ?? latest.Last,
                Phone = saved.Phone ?? latest.Phone,
                Vcard = saved.Vcard ?? latest.Vcard,
            },
            _ => null,
        };
        return Equals(supplemented, previous) ? null : supplemented;
    }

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
        db.InAccount<DetailRecoveryTarget>(scope).Where(row => row.Outcome == DetailRecoveryOutcome.Recovered && row.Detail != null);

    private static IQueryable<MediaRevision> LocatedPhotos(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<MediaRevision>(scope).Where(row => row.Kind == CapturedMediaKind.Photo && row.SourceId != null && row.ProtectedLocator != null);

    private sealed record RecoveredDetail(ArchivedMessageDetail Detail, long? CheckedAt);

    private static Dictionary<ObservationId, RecoveredDetail> ReadRecoveredDetails(ArchiveDbContext db, AccountArchive scope,
        ObservationId[] observations)
    {
        if (observations.Length == 0)
            return [];
        return RecoveredDetails(db, scope).Where(row => observations.Contains(row.ObservationId))
            .Select(row => new { row.ObservationId, row.JobId, row.Detail, row.CheckedAt })
            .GroupBy(row => row.ObservationId).Select(group => group.OrderByDescending(row => row.JobId).First())
            .AsEnumerable().ToDictionary(row => row.ObservationId, row =>
                new RecoveredDetail(ArchivedDetailJson.Read(row.Detail)!, row.CheckedAt));
    }
}
