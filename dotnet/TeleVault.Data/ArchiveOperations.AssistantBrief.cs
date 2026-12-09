using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int BriefPageSize = 24;

    public AssistantEvidencePage ReadAssistantBriefEvidence(ArchiveSourceIdentity source, AssistantEvidenceWindow? window, CancellationToken cancellation)
        => _database.ReadViewer(db =>
        {
            var key = WorkspaceKey(source.Workspace);
            var permitted = SourcePeers(db, key, new(source.Owner), source.Source);
            var observations = db.InWorkspace<MessageObservationRow>(key).Where(row =>
                permitted.Any(peer => peer.AccountId == row.AccountId && peer.Id == row.Message.PeerId));
            var through = window is { } saved ? new ObservationId(saved.Through) :
                observations.OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault();
            var retained = observations.Where(row => row.Id <= through);
            // A live edit after the first page cannot move a message above that scan's cursor.
            var current = retained.Where(row => row.Disposition == ObservationDisposition.Current &&
                !retained.Any(later => later.AccountId == row.AccountId && later.MessageId == row.MessageId &&
                    later.Disposition == ObservationDisposition.Current && later.Id > row.Id));
            var evidence = from row in current
                           join peer in permitted on new { row.AccountId, row.Message.PeerId } equals new { peer.AccountId, PeerId = peer.Id }
                           select new
                           {
                               row.AccountId, row.Message.PeerId, peer.Name, row.Message.SourceId, row.Id, row.SentAt,
                               row.Body, row.TextEntities, row.EditedAt, row.Deleted, row.Batch.ObservedAt, row.Batch.Origin,
                               Activity = retained.Where(revision => revision.AccountId == row.AccountId && revision.MessageId == row.MessageId)
                                   .OrderByDescending(revision => revision.Id).Select(revision => revision.Id).First(),
                               HasUnresolvedRevision = retained.Any(revision => revision.AccountId == row.AccountId &&
                                   revision.MessageId == row.MessageId && revision.Disposition == ObservationDisposition.Unresolved),
                           };
            if (window is { } continuation)
            {
                var boundary = new ObservationId(continuation.Before);
                evidence = evidence.Where(row => row.Activity < boundary);
            }
            var page = evidence.OrderByDescending(row => row.Activity).Take(BriefPageSize + 1).AsEnumerable()
                .Select(row => new AssistantEvidenceMessage(row.AccountId.Value,
                row.PeerId.Value, row.Name, row.SourceId.Value, row.Id.Value, row.Activity.Value,
                row.Deleted ? null : ArchivedTextPreview.Conceal(row.Body, row.TextEntities),
                row.SentAt, row.EditedAt, row.ObservedAt, row.Origin, row.Deleted, row.HasUnresolvedRevision)).ToArray();
            bool gap = db.InWorkspace<AccountControl>(key).Any(account =>
                account.HasKnownCaptureGap && permitted.Any(chat => chat.AccountId == account.AccountId));
            return new AssistantEvidencePage(page.Take(BriefPageSize).ToArray(), through.Value,
                page.Length > BriefPageSize ? page[BriefPageSize - 1].ActivityObservation : null, gap);
        }, cancellation);
}
