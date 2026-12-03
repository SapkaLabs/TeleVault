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
            var unresolved = db.InWorkspace<MessageObservationRow>(key).Where(row => row.Disposition == ObservationDisposition.Unresolved);
            if (before is { } position)
            {
                var boundary = new ObservationId(position);
                current = current.Where(row => row.ObservationId < boundary);
            }
            var page = (from row in current
                        join peer in permitted on new { row.AccountId, row.PeerId } equals new { peer.AccountId, PeerId = peer.Id }
                        orderby row.ObservationId descending
                        select new
                        {
                            row.AccountId, row.PeerId, peer.Name, row.SourceId, row.ObservationId, row.SentAt,
                            row.Observation.Body, row.Observation.TextEntities, row.Observation.EditedAt,
                            row.Observation.Deleted, row.Observation.Batch.ObservedAt, row.Observation.Batch.Origin,
                            HasUnresolvedRevision = unresolved.Any(revision => revision.AccountId == row.AccountId && revision.MessageId == row.MessageId),
                        }).Take(BriefPageSize + 1).AsEnumerable().Select(row => new AssistantEvidenceMessage(row.AccountId.Value,
                row.PeerId.Value, row.Name, row.SourceId.Value, row.ObservationId.Value,
                row.Deleted ? null : ArchivedTextPreview.Conceal(row.Body, row.TextEntities),
                row.SentAt, row.EditedAt, row.ObservedAt, row.Origin, row.Deleted, row.HasUnresolvedRevision)).ToArray();
            bool gap = db.InWorkspace<AccountControl>(key).Any(account =>
                account.HasKnownCaptureGap && permitted.Any(chat => chat.AccountId == account.AccountId));
            return new AssistantEvidencePage(page.Take(BriefPageSize).ToArray(),
                page.Length > BriefPageSize ? page[BriefPageSize - 1].Observation : null, gap);
        }, cancellation);
}
