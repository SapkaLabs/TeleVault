using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public IOriginalDigestTally OpenOriginalDigestTally() => _database.OpenOriginalDigestTally();

    public OriginalConsolidationExclusions CountOriginalConsolidationExclusions(AccountArchive scope) =>
        _database.Read<OriginalConsolidationExclusions>(db =>
        {
            var blobs = db.InAccount<Blob>(scope).Where(blob => !blob.Retired);
            var originals = db.InAccount<MediaAcquisition>(scope);
            var jobs = db.InAccount<ArchiveJob>(scope).Where(job =>
                job.Status != ArchiveJobStatus.Complete && job.Status != ArchiveJobStatus.Cancelled);
            return new(blobs.LongCount(blob => originals.Any(row => row.BlobId == blob.Id &&
                    (row.Phase != MediaRecoveryPhase.Available || row.Damaged))),
                blobs.LongCount(blob => originals.Any(row => row.BlobId == blob.Id && jobs.Any(job => job.Id == row.JobId))));
        });

    public IReadOnlyList<OriginalDuplicateGroup> ReadOriginalDuplicateGroups(AccountArchive scope,
        OriginalDuplicateGroup? after, int limit) => _database.Read(db =>
        // Available = 5, Complete = 7, Cancelled = 8. The literal availability predicate matches the SQLite partial index.
        db.Database.SqlQuery<OriginalDuplicateGroup>($"""
            SELECT acquisition.Received AS Length, COUNT(DISTINCT acquisition.BlobId) AS Paths
            FROM MediaAcquisition AS acquisition
            JOIN Blob AS blob ON (blob.WorkspaceId, blob.AccountId, blob.Id) =
                (acquisition.WorkspaceId, acquisition.AccountId, acquisition.BlobId)
            WHERE acquisition.WorkspaceId = {scope.WorkspaceId} AND acquisition.AccountId = {scope.AccountId}
                AND acquisition.Phase = 5 AND acquisition.Damaged = 0 AND blob.Retired = 0
                AND acquisition.Received > {after?.Length ?? -1}
                AND NOT EXISTS (
                    SELECT 1 FROM MediaAcquisition AS reference
                    LEFT JOIN ArchiveJob AS job ON (job.WorkspaceId, job.AccountId, job.Id) =
                        (reference.WorkspaceId, reference.AccountId, reference.JobId)
                    WHERE (reference.WorkspaceId, reference.AccountId, reference.BlobId) =
                        (acquisition.WorkspaceId, acquisition.AccountId, acquisition.BlobId)
                        AND (reference.Phase <> 5 OR reference.Damaged <> 0 OR job.Status NOT IN (7, 8))
                )
            GROUP BY acquisition.Received
            HAVING COUNT(DISTINCT acquisition.BlobId) > 1
            ORDER BY acquisition.Received LIMIT {limit}
            """).ToArray());

    public IReadOnlyList<long> ReadOriginalDuplicatePaths(AccountArchive scope, OriginalDuplicateGroup group,
        long after, int limit) => _database.Read(db =>
    {
        var cursor = new BlobId(after);
        return ConsolidationSources(db, scope).Where(row => row.Phase == MediaRecoveryPhase.Available && !row.Damaged &&
                row.Received == group.Length && row.BlobId > cursor)
            .Select(row => row.BlobId).Distinct().OrderBy(id => id).Take(limit).AsEnumerable().Select(id => id.Value).ToArray();
    });

    public OriginalConsolidationCandidate? ReadConsolidationCandidate(AccountArchive scope, long blob, OriginalDuplicateGroup group) =>
        _database.Read<OriginalConsolidationCandidate?>(db =>
        {
            var id = new BlobId(blob);
            var original = ConsolidationSources(db, scope).Where(row => row.BlobId == id &&
                    row.Phase == MediaRecoveryPhase.Available && !row.Damaged &&
                    row.Received == group.Length)
                .OrderBy(row => row.MediaId).Include(row => row.Blob).FirstOrDefault();
            if (original is null)
                return null;
            try { return new(blob, ReadManifest(db, original)); }
            catch (InvalidDataException) { return new(blob, null); }
            catch (ArgumentException) { return new(blob, null); }
        });

    public OriginalConsolidationCommit ConsolidateVerifiedOriginal(AccountArchive scope, long blob,
        VerifiedOriginalPublication proof, int limit) => _database.Write<OriginalConsolidationCommit>(db =>
    {
        var id = new BlobId(blob);
        var source = db.InAccount<Blob>(scope).SingleOrDefault(row =>
            row.Id == id && row.StorageKey == proof.Source.Key &&
            row.VerificationRevision == proof.Source.VerificationRevision && !row.Retired);
        if (source is null)
            return new(OriginalConsolidationState.SourceChanged, 0);

        var sourceDigest = proof.Source.Digest.ToArray();
        var originals = ConsolidationSources(db, scope).Where(row => row.BlobId == id &&
            row.Phase == MediaRecoveryPhase.Available && !row.Damaged && row.Received == proof.Source.Length && row.Digest == sourceDigest);
        var references = originals.OrderBy(row => row.MediaId).Take(limit).ToArray();
        if (references.Length == 0)
            return new(OriginalConsolidationState.SourceChanged, 0);

        var survivor = FindCanonicalBlob(db, scope, proof.Content);
        if (survivor is null || survivor.Id == source.Id)
        {
            if (proof.VerifiedSurvivor is not null)
                return new(OriginalConsolidationState.SurvivorChanged, 0);
            IndexVerifiedOriginal(source, proof.Content);
            return new(OriginalConsolidationState.Indexed, 0);
        }

        if (proof.VerifiedSurvivor is not { } retained || retained.Key != survivor.StorageKey ||
            retained.VerificationRevision != survivor.VerificationRevision ||
            retained.Length != proof.Source.Length)
            return new(OriginalConsolidationState.SurvivorChanged, 0);
        var survivorDigest = retained.Digest.ToArray();
        if (!db.InAccount<MediaAcquisition>(scope).Any(row =>
                row.BlobId == survivor.Id && row.Phase == MediaRecoveryPhase.Available && !row.Damaged &&
                row.Received == retained.Length && row.Digest == survivorDigest))
            return new(OriginalConsolidationState.SurvivorChanged, 0);

        StoreVerifiedIdentity(source, proof.Content);
        var media = references.Select(row => row.MediaId).ToArray();
        foreach (var reference in references)
            RepointOriginal(reference, survivor, retained);
        db.SaveChanges();
        RetireUnreferencedBlob(db, source);
        var peers = db.InAccount<MediaRevision>(scope).Where(row => media.Contains(row.Id))
            .Select(row => row.Observation.Message.PeerId).Distinct().ToArray();
        Notify(db, scope, ArchiveResource.Archive, peers);
        return new(OriginalConsolidationState.Repointed, references.Length);
    });

    private static IQueryable<MediaAcquisition> ConsolidationSources(ArchiveDbContext db, AccountArchive scope)
    {
        var originals = db.InAccount<MediaAcquisition>(scope);
        var active = db.InAccount<ArchiveJob>(scope).Where(job =>
            job.Status != ArchiveJobStatus.Complete && job.Status != ArchiveJobStatus.Cancelled);
        return originals.Where(row => !row.Blob.Retired && !originals.Any(reference => reference.BlobId == row.BlobId &&
            (reference.Phase != MediaRecoveryPhase.Available || reference.Damaged || active.Any(job => job.Id == reference.JobId))));
    }
}
