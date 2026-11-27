using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public bool TryRetainCompressedCopy(LiveCaptureAuthority authority, MediaRevisionId revision, Guid delivery,
        MediaManifest original, byte[] verifiedBytes)
    {
        if (delivery == Guid.Empty || original.Length > ReaderCompressedCopy.MaximumInputBytes ||
            verifiedBytes.Length == 0 || verifiedBytes.Length >= original.Length)
            throw new ArgumentException("The verified copy must be smaller than its original.");

        var scope = authority.Scope;
        return _database.Write(db =>
        {
            if (!HasAuthority(db, authority) || !HasProcessingOriginal(db, scope, revision, original))
                return false;
            var file = db.InAccount<MediaRevision>(scope).Where(row => row.Id == revision)
                .Select(row => new { row.Observation.Message.PeerId }).Single();
            if (!db.InAccount<Peer>(scope).Any(row => row.Id == file.PeerId && row.Selected))
                return false;

            var existing = db.InAccount<ArchivedCompressedCopy>(scope).SingleOrDefault(row => row.MediaId == revision);
            if (existing is not null)
                return existing.Delivery == delivery && existing.Content.AsSpan().SequenceEqual(verifiedBytes);

            db.Add(new ArchivedCompressedCopy
            {
                WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), MediaId = revision, Delivery = delivery,
                InputBytes = original.Length, OutputBytes = verifiedBytes.Length, VerifiedAt = CaptureTime, Content = verifiedBytes,
            });
            Notify(db, scope, ArchiveResource.Archive, [file.PeerId]);
            return true;
        });
    }

    public byte[] ReadCompressedCopy(AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision, long applicationUser,
        CancellationToken cancellation) => _database.ReadViewer(db =>
    {
        var peer = new PeerId(anchor.Chat);
        var message = new SourceMessageId(anchor.Message);
        var permitted = PermittedPeers(db, scope, applicationUser);
        var current = db.InAccount<MediaRevision>(scope).Where(row => row.Id == revision &&
            row.Observation.Message.PeerId == peer && row.Observation.Message.SourceId == message);
        if (!current.Any() || permitted is not null && !permitted.Any(row => row.Id == peer))
            throw MissingTarget();
        return db.InAccount<ArchivedCompressedCopy>(scope).Where(row => row.MediaId == revision)
            .Select(row => row.Content).SingleOrDefault() ?? throw MissingTarget();
    }, cancellation);

    private static bool HasProcessingOriginal(ArchiveDbContext db, AccountArchive scope, MediaRevisionId revision, MediaManifest original)
    {
        var digest = original.Digest.ToArray();
        var latest = from media in db.InAccount<MediaRevision>(scope)
                     join document in db.InAccount<SearchDocument>(scope) on media.ObservationId equals document.ObservationId
                     where media.Id == revision
                     select media.Id;
        return Available(db, scope, revision).Any(row => row.Blob.StorageKey == original.Key && row.Digest == digest &&
            row.Received == original.Length && latest.Contains(row.MediaId));
    }
}
