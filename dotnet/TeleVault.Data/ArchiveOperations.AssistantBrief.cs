using TeleVault.Worker.Storage;
using TeleVault.Contracts;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int BriefPageSize = 24;

    public AssistantEvidencePage ReadAssistantBriefEvidence(Principal principal, long? before, CancellationToken cancellation)
        => _database.ReadViewer(db =>
        {
            var key = WorkspaceKey(principal.Workspace);
            var permitted = VisiblePeers(db, key, new(principal.ApplicationUser), db.InWorkspace<Peer>(key));
            var current = db.InWorkspace<CurrentConversation>(key);
            var observations = db.InWorkspace<MessageObservationRow>(key);
            var evidence = from row in current
                           join peer in permitted on new { row.AccountId, row.PeerId } equals new { peer.AccountId, PeerId = peer.Id }
                           let revisions = observations.Where(revision => revision.AccountId == row.AccountId && revision.MessageId == row.MessageId)
                           select new
                           {
                               row.AccountId, row.PeerId, peer.Name, row.SourceId, row.ObservationId, row.SentAt,
                               row.Observation.Body, row.Observation.TextEntities, row.Observation.EditedAt,
                               row.Observation.Deleted, row.Observation.Batch.ObservedAt, row.Observation.Batch.Origin,
                               Activity = revisions.OrderByDescending(revision => revision.Id).Select(revision => revision.Id).First(),
                               HasUnresolvedRevision = revisions.Any(revision => revision.Disposition == ObservationDisposition.Unresolved),
                           };
            if (before is { } position)
            {
                var boundary = new ObservationId(position);
                evidence = evidence.Where(row => row.Activity < boundary);
            }
            var page = evidence.OrderByDescending(row => row.Activity).Take(BriefPageSize + 1).AsEnumerable()
                .Select(row => new AssistantEvidenceMessage(row.AccountId.Value,
                row.PeerId.Value, row.Name, row.SourceId.Value, row.ObservationId.Value, row.Activity.Value,
                row.Deleted ? null : ArchivedTextPreview.Conceal(row.Body, row.TextEntities),
                row.SentAt, row.EditedAt, row.ObservedAt, row.Origin, row.Deleted, row.HasUnresolvedRevision)).ToArray();
            bool gap = db.InWorkspace<AccountControl>(key).Any(account =>
                account.HasKnownCaptureGap && permitted.Any(chat => chat.AccountId == account.AccountId));
            return new AssistantEvidencePage(page.Take(BriefPageSize).ToArray(),
                page.Length > BriefPageSize ? page[BriefPageSize - 1].ActivityObservation : null, gap);
        }, cancellation);
}
