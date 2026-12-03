using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public IOriginalDigestTally OpenOriginalDigestTally() => _database.OpenOriginalDigestTally();

    public OriginalConsolidationExclusions CountOriginalConsolidationExclusions(AccountArchive scope, CancellationToken cancellation = default) =>
        _database.ReadViewer<OriginalConsolidationExclusions>(db =>
        {
            var blobs = db.InAccount<Blob>(scope).Where(blob => !blob.Retired);
            var originals = db.InAccount<MediaAcquisition>(scope);
            var jobs = db.InAccount<ArchiveJob>(scope).Where(job =>
                job.Status != ArchiveJobStatus.Complete && job.Status != ArchiveJobStatus.Cancelled);
            return new(blobs.LongCount(blob => originals.Any(row => row.BlobId == blob.Id &&
                    (row.Phase != MediaRecoveryPhase.Available || row.Damaged))),
                blobs.LongCount(blob => originals.Any(row => row.BlobId == blob.Id && jobs.Any(job => job.Id == row.JobId))));
        }, cancellation);

    public IReadOnlyList<OriginalDuplicateGroup> ReadOriginalDuplicateGroups(AccountArchive scope,
        OriginalDuplicateGroup? after, int limit, CancellationToken cancellation = default) =>
        _database.ReadViewer(db => _database.ReadOriginalDuplicateGroups(db, scope, after, limit), cancellation);

    public IReadOnlyList<long> ReadOriginalDuplicatePaths(AccountArchive scope, OriginalDuplicateGroup group,
        long after, int limit, CancellationToken cancellation = default) => _database.ReadViewer(db =>
    {
        var cursor = new BlobId(after);
        return ConsolidationSources(db, scope).Where(row => row.Phase == MediaRecoveryPhase.Available && !row.Damaged &&
                row.Received == group.Length && row.BlobId > cursor)
            .Select(row => row.BlobId).Distinct().OrderBy(id => id).Take(limit).AsEnumerable().Select(id => id.Value).ToArray();
    }, cancellation);

    public OriginalConsolidationCandidate? ReadConsolidationCandidate(AccountArchive scope, long blob, OriginalDuplicateGroup group,
        CancellationToken cancellation = default) =>
        _database.ReadViewer<OriginalConsolidationCandidate?>(db =>
        {
            var id = new BlobId(blob);
            var original = ConsolidationSources(db, scope).Where(row => row.BlobId == id &&
                    row.Phase == MediaRecoveryPhase.Available && !row.Damaged &&
                    row.Received == group.Length)
                .OrderBy(row => row.MediaId).Include(row => row.Blob).FirstOrDefault();
            if (original is null)
                return null;
            return new(blob, ReadConsolidationManifest(db, original));
        }, cancellation);

    public IReadOnlyList<OriginalConsolidationUpgrade> ReadOriginalConsolidationUpgrades(AccountArchive? after, int limit,
        CancellationToken cancellation) => _database.ReadViewer<IReadOnlyList<OriginalConsolidationUpgrade>>(db =>
    {
        var workspace = new WorkspaceId(after?.WorkspaceId ?? 0);
        var account = new TelegramAccountId(after?.AccountId ?? 0);
        return PendingConsolidationUpgrades(db)
            .Where(row => row.WorkspaceId > workspace || (row.WorkspaceId == workspace && row.AccountId > account))
            .OrderBy(row => row.WorkspaceId).ThenBy(row => row.AccountId).Take(limit).AsEnumerable()
            .Select(row => new OriginalConsolidationUpgrade(new(row.WorkspaceId.Value, row.AccountId.Value),
                row.OriginalConsolidationThrough!.Value)).ToArray();
    }, cancellation);

    public bool HasPendingOriginalConsolidationUpgrades(CancellationToken cancellation) =>
        _database.ReadViewer(db => PendingConsolidationUpgrades(db).Any(), cancellation);

    private static IQueryable<AccountControl> PendingConsolidationUpgrades(ArchiveDbContext db) =>
        db.Set<AccountControl>().Where(row => row.OriginalConsolidationThrough != null);

    public IReadOnlyList<long> ReadUpgradeOriginals(OriginalConsolidationUpgrade upgrade, int limit, CancellationToken cancellation) =>
        _database.ReadViewer<IReadOnlyList<long>>(db =>
        {
            var bound = new BlobId(upgrade.Through);
            var candidates = AvailableConsolidationSources(db, upgrade.Scope);
            return db.InAccount<Blob>(upgrade.Scope).Where(blob => blob.Id <= bound && !blob.Retired &&
                    candidates.Any(row => row.BlobId == blob.Id))
                .OrderByDescending(blob => blob.Id).Take(limit).Select(blob => blob.Id).AsEnumerable().Select(id => id.Value).ToArray();
        }, cancellation);

    public UpgradeOriginalCandidate ReadUpgradeOriginal(AccountArchive scope, long blob, CancellationToken cancellation) =>
        _database.ReadViewer(db =>
        {
            var id = new BlobId(blob);
            var activeJobs = ActiveConsolidationJobs(db, scope);
            var candidates = AvailableConsolidationSources(db, scope).Where(row => row.BlobId == id);
            var original = candidates.OrderBy(row => row.MediaId).Include(row => row.Blob).FirstOrDefault();
            if (original is null)
                return new UpgradeOriginalCandidate(null, false);
            if (candidates.Any(row => activeJobs.Any(job => job.Id == row.JobId)))
                return new UpgradeOriginalCandidate(null, true);
            return new(ReadConsolidationManifest(db, original), false);
        }, cancellation);

    public bool AdvanceOriginalConsolidationUpgrade(OriginalConsolidationUpgrade upgrade, long through, IReadOnlyList<long> deferred) => _database.Write(db =>
    {
        var control = db.InAccount<AccountControl>(upgrade.Scope).SingleOrDefault();
        if (control is null || control.OriginalConsolidationThrough != upgrade.Through)
            return false;
        if (deferred.Count != 0)
        {
            var ids = deferred.Select(id => new BlobId(id)).ToArray();
            foreach (var blob in db.InAccount<Blob>(upgrade.Scope).Where(blob => !blob.Retired && ids.Contains(blob.Id)))
                blob.OriginalConsolidationDeferred = true;
        }
        control.OriginalConsolidationThrough = through;
        return true;
    });

    public IReadOnlyList<long> ReadDeferredUpgradeOriginals(AccountArchive scope, long after, int limit, CancellationToken cancellation) =>
        _database.ReadViewer<IReadOnlyList<long>>(db =>
        {
            var cursor = new BlobId(after);
            return db.InAccount<Blob>(scope).Where(blob => blob.OriginalConsolidationDeferred && blob.Id > cursor)
                .OrderBy(blob => blob.Id).Take(limit).Select(blob => blob.Id).AsEnumerable().Select(id => id.Value).ToArray();
        }, cancellation);

    public void ClearDeferredUpgradeOriginals(AccountArchive scope, IReadOnlyList<long> completed) => Write(db =>
    {
        var ids = completed.Select(id => new BlobId(id)).ToArray();
        foreach (var blob in db.InAccount<Blob>(scope).Where(blob => blob.OriginalConsolidationDeferred && ids.Contains(blob.Id)))
            blob.OriginalConsolidationDeferred = false;
    });

    public bool FinishOriginalConsolidationUpgrade(AccountArchive scope) => _database.Write(db =>
    {
        var control = db.InAccount<AccountControl>(scope).SingleOrDefault();
        if (control?.OriginalConsolidationThrough != 0 || db.InAccount<Blob>(scope).Any(blob => blob.OriginalConsolidationDeferred))
            return false;
        control.OriginalConsolidationThrough = null;
        Audit(db, control.WorkspaceId, control.AccountId, null, "startup-original-consolidation-completed", db.AllocateId());
        return true;
    });

    private static MediaManifest? ReadConsolidationManifest(ArchiveDbContext db, MediaAcquisition original)
    {
        try { return ReadManifest(db, original); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException) { return null; }
    }

    public OriginalConsolidationAudit BeginOriginalConsolidation(AccountArchive scope, long actor) =>
        _database.Write(db =>
        {
            var target = Account(db, scope) ?? throw MissingTarget();
            long revision = db.AllocateId();
            Audit(db, target.WorkspaceId, target.AccountId, new(actor), "original-consolidation-started", revision);
            return new OriginalConsolidationAudit(scope, actor, revision);
        });

    public void FinishOriginalConsolidation(OriginalConsolidationAudit audit, OriginalConsolidationOutcome outcome) => Write(db =>
    {
        var action = outcome switch
        {
            OriginalConsolidationOutcome.Completed => "original-consolidation-completed",
            OriginalConsolidationOutcome.CleanupDeferred => "original-consolidation-cleanup-deferred",
            _ => "original-consolidation-interrupted",
        };
        Audit(db, new(audit.Scope.WorkspaceId), new TelegramAccountId(audit.Scope.AccountId), new ApplicationUserId(audit.Actor),
            action, audit.Revision);
    });

    public OriginalConsolidationCommit ConsolidateVerifiedOriginal(AccountArchive scope, long blob,
        VerifiedOriginalPublication proof, int limit) => _database.Write<OriginalConsolidationCommit>(db =>
    {
        var id = new BlobId(blob);
        var source = db.InAccount<Blob>(scope).SingleOrDefault(row => row.Id == id);
        if (source is null || source.Retired)
            return new(OriginalConsolidationState.SourceGone, 0);
        if (source.StorageKey != proof.Source.Key || source.VerificationRevision != proof.Source.VerificationRevision)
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
        var active = ActiveConsolidationJobs(db, scope);
        return AvailableConsolidationSources(db, scope).Where(row => !originals.Any(reference => reference.BlobId == row.BlobId &&
            active.Any(job => job.Id == reference.JobId)));
    }

    private static IQueryable<MediaAcquisition> AvailableConsolidationSources(ArchiveDbContext db, AccountArchive scope)
    {
        var originals = db.InAccount<MediaAcquisition>(scope);
        return originals.Where(row => !row.Blob.Retired && !originals.Any(reference => reference.BlobId == row.BlobId &&
            (reference.Phase != MediaRecoveryPhase.Available || reference.Damaged)));
    }

    private static IQueryable<ArchiveJob> ActiveConsolidationJobs(ArchiveDbContext db, AccountArchive scope) =>
        db.InAccount<ArchiveJob>(scope).Where(job => job.Status != ArchiveJobStatus.Complete && job.Status != ArchiveJobStatus.Cancelled);
}
