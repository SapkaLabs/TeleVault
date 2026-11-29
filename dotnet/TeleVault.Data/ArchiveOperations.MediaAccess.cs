using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int MediaWakePageSize = 64;

    public MediaChatTarget? ReadMediaClaimChat(LiveCaptureAuthority authority) => _database.Read(db =>
    {
        if (!HasAuthority(db, authority))
            return null;
        var scope = authority.Scope;
        var next = EligibleMediaClaims(db, scope, Now).Select(row => new
        {
            row.PeerId, row.Peer.Kind, row.Peer.SourceId, MediaKind = row.Media!.Kind,
            Phase = row.Media.Acquisition == null ? MediaRecoveryPhase.Receiving : row.Media.Acquisition.Phase,
        }).FirstOrDefault();
        return next is not null && MayReadTelegram(next.MediaKind, next.Phase)
            ? new MediaChatTarget(next.PeerId.Value, new(next.Kind, next.SourceId.Value), MediaProtectedPeers(db, scope))
            : null;
    });

    public IReadOnlyList<MediaChatTarget> ReadWaitingMediaChats(LiveCaptureAuthority authority, long after) =>
        _database.Read<IReadOnlyList<MediaChatTarget>>(db =>
        {
            if (!HasAuthority(db, authority))
                return [];
            var scope = authority.Scope;
            if (MediaCooldowns(db.InAccount<ArchiveJob>(scope).Where(row => row.Kind == ArchiveJobKind.Media), Now).Any())
                return [];
            var floor = new PeerId(after);
            var pending = db.InAccount<MediaAcquisition>(scope).Where(row =>
                row.Outcome == ArchiveJobCondition.WaitingForChatAccess && row.WaitingPeerId > floor &&
                row.Phase == MediaRecoveryPhase.Receiving && !row.Damaged);
            var peers = db.InAccount<Peer>(scope);
            var chats = (from waiting in pending.Select(row => row.WaitingPeerId).Distinct()
                         join peer in peers on waiting equals (PeerId?)peer.Id
                         where peer.Selected
                         orderby peer.Id
                         select new { peer.Id, peer.Kind, peer.SourceId }).Take(8).ToArray();
            if (chats.Length == 0)
                return [];
            var protectedPeers = MediaProtectedPeers(db, scope);
            return chats.Select(chat => new MediaChatTarget(chat.Id.Value, new(chat.Kind, chat.SourceId.Value), protectedPeers)).ToArray();
        });

    public bool WakeMediaChat(LiveCaptureAuthority authority, MediaChatTarget target,
        Func<TelegramPeer, TelegramChatReadAccess> readAccess) => _database.Write(db =>
    {
        if (!HasAuthority(db, authority) || readAccess(target.Peer) != TelegramChatReadAccess.Readable)
            return false;
        var scope = authority.Scope;
        var peer = new PeerId(target.Chat);
        var source = new SourcePeerId(target.Peer.Id);
        if (!db.InAccount<Peer>(scope).Any(row =>
            row.Id == peer && row.Kind == target.Peer.Kind && row.SourceId == source && row.Selected))
            return false;

        var waiting = db.InAccount<MediaAcquisition>(scope).Where(row =>
            row.Outcome == ArchiveJobCondition.WaitingForChatAccess && row.WaitingPeerId == peer &&
            row.Phase == MediaRecoveryPhase.Receiving && !row.Damaged);
        var jobs = db.InAccount<ArchiveJob>(scope).Where(row => row.Kind == ArchiveJobKind.Media &&
            row.Status == ArchiveJobStatus.Waiting && row.Condition == ArchiveJobCondition.WaitingForChatAccess &&
            row.PeerId == peer && row.AttemptId == null);
        var page = (from original in waiting
                    join job in jobs on new { Id = original.JobId, Media = (MediaRevisionId?)original.MediaId }
                        equals new { job.Id, Media = job.MediaId }
                    orderby original.MediaId
                    select new { Original = original, Job = job }).Take(MediaWakePageSize).ToArray();
        foreach (var match in page)
        {
            RecordMediaOutcome(match.Original, null);
            (match.Job.Status, match.Job.Condition, match.Job.EligibleAt) = (ArchiveJobStatus.Ready, null, 0);
        }
        if (page.Length == 0)
            return false;
        Notify(db, scope, ArchiveResource.Archive, [peer]);
        Notify(db, scope, ArchiveResource.Work);
        return true;
    });

    private static ImmutableArray<byte> MediaProtectedPeers(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<SourceCheckpoint>(scope).Select(row => row.ProtectedPeers).SingleOrDefault() is { } bytes
            ? ImmutableArray.Create(bytes) : [];

    private static void RecordMediaOutcome(MediaAcquisition original, ArchiveJobCondition? outcome, PeerId? blockedPeer = null)
    {
        original.Outcome = outcome;
        original.OutcomeAt = outcome.HasValue ? Now : null;
        original.WaitingPeerId = blockedPeer;
    }

    private static MediaAcquisition? InheritMediaOutcome(ArchiveDbContext db, ArchiveJob job, MediaRevision media, MediaAcquisition? previous)
    {
        if (previous is null || previous.SourceFailures == 0 && previous.Outcome is null)
            return null;
        var original = CreateMediaAcquisition(db, job, media.Id);
        original.SourceFailures = job.Failures = previous.SourceFailures;
        original.OutcomeAt = previous.OutcomeAt;
        (job.Status, job.Condition) = previous.Outcome switch
        {
            ArchiveJobCondition.WaitingForChatAccess => (ArchiveJobStatus.Waiting, previous.Outcome),
            ArchiveJobCondition.SourceRevisionUnavailable or ArchiveJobCondition.LegacyMediaReasonUnknown or ArchiveJobCondition.SourceSizeLimit =>
                (ArchiveJobStatus.SourceUnavailable, previous.Outcome),
            ArchiveJobCondition.AutomaticRetriesStopped => (ArchiveJobStatus.NeedsAttention, previous.Outcome),
            ArchiveJobCondition.AmbiguousMediaFailure => (ArchiveJobStatus.RetryScheduled, previous.Outcome),
            _ => (ArchiveJobStatus.Ready, (ArchiveJobCondition?)null),
        };
        original.Outcome = job.Condition;
        if (job.Condition == ArchiveJobCondition.WaitingForChatAccess)
            original.WaitingPeerId = job.PeerId;
        if (job.Status == ArchiveJobStatus.RetryScheduled)
            job.EligibleAt = db.InAccount<ArchiveJob>(Scope(job)).Where(row => row.Id == previous.JobId)
                .Select(row => (long?)row.EligibleAt).SingleOrDefault() ?? 0;
        media.Acquisition = original;
        return original;
    }
}
