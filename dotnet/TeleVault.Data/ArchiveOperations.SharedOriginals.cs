using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public bool IsMediaTransferCurrent(ArchiveMediaTransfer transfer) => _database.Read(db => OwnedMedia(db, transfer) is not null);

    public bool CanPublishDetachedOriginal(MediaPublication claim, MediaManifest manifest) =>
        _database.Read(db => DetachedPublicationLease(db, claim, manifest) is not null);

    public MediaManifest? ReadOriginalTransferManifest(ArchiveMediaTransfer transfer) => _database.Read(db =>
    {
        var claim = transfer.Claim;
        var original = Acquisition(db, claim.Scope, claim.Revision);
        if (!Matches(original, claim, transfer.Prefix.Key, transfer.Prefix.Length, transfer.Prefix.Digest) ||
            original!.Phase != transfer.Phase || original.Checked != transfer.Checked)
            return null;
        return ReadManifest(db, original);
    });

    public bool IsOriginalPublicationAcknowledged(ArchiveMediaTransfer transfer) => _database.Read(db =>
        AlreadyPublished(db, transfer.Claim, transfer.Prefix.Key, transfer.Prefix.Length, transfer.Prefix.Digest));

    public bool IsOriginalPublicationAcknowledged(MediaPublication claim, MediaManifest manifest) => _database.Read(db =>
        AlreadyPublished(db, claim, manifest.Key, manifest.Length, manifest.Digest));

    public MediaManifest? FindCanonicalOriginal(AccountArchive scope, OriginalContentIdentity identity) => _database.Read(db =>
    {
        var blob = FindCanonicalBlob(db, scope, identity);
        return blob is null ? null : LoadBlobManifest(db, blob, identity.Length);
    });

    private static Blob? FindCanonicalBlob(ArchiveDbContext db, AccountArchive scope, OriginalContentIdentity identity)
    {
        var sha256 = identity.Sha256.ToArray();
        return db.InAccount<Blob>(scope).SingleOrDefault(row =>
            row.ContentLength == identity.Length && row.ContentSha256 == sha256 && row.Canonical == true && !row.Retired);
    }

    private static MediaManifest LoadBlobManifest(ArchiveDbContext db, Blob blob, long length)
    {
        var chunks = db.InAccount<VerifiedChunk>(Scope(blob)).Where(row => row.BlobId == blob.Id)
            .OrderBy(row => row.Offset).ToList().Select(row => row.ToChunk()).ToImmutableArray();
        return new MediaManifest(blob.StorageKey, length, chunks);
    }

    private static bool TryShareOriginal(ArchiveDbContext db, MediaAcquisition original, VerifiedOriginalPublication? proof)
    {
        if (proof is null)
            return true;
        var source = original.Blob;
        if (proof.Source.Key != source.StorageKey || proof.Source.Length != original.Received ||
            !original.Digest.AsSpan().SequenceEqual(proof.Source.Digest.AsSpan()) ||
            proof.Content.Length != original.Received || source.Retired)
            throw new InvalidDataException("The verified original no longer matches its publication.");

        var canonical = FindCanonicalBlob(db, Scope(original), proof.Content);
        if (canonical is null)
        {
            if (proof.VerifiedSurvivor is not null)
                return false;
            canonical = source;
            IndexVerifiedOriginal(canonical, proof.Content);
        }
        else if (canonical.Id != source.Id)
        {
            if (proof.VerifiedSurvivor is not { } survivor || survivor.Key != canonical.StorageKey ||
                survivor.Length != original.Received)
                return false;
            StoreVerifiedIdentity(source, proof.Content);
            RepointOriginal(original, canonical, survivor);
            RetireUnreferencedBlob(db, source, original.MediaId);
        }
        return true;
    }

    private static void IndexVerifiedOriginal(Blob blob, OriginalContentIdentity content)
    {
        StoreVerifiedIdentity(blob, content);
        blob.Canonical = true;
    }

    private static void StoreVerifiedIdentity(Blob blob, OriginalContentIdentity content)
    {
        blob.ContentLength = content.Length;
        blob.ContentSha256 = content.Sha256.ToArray();
    }

    private static void RepointOriginal(MediaAcquisition original, Blob survivor, MediaManifest manifest)
    {
        original.Blob = survivor;
        original.BlobId = survivor.Id;
        original.Digest = manifest.Digest.ToArray();
    }

    private static void RetireUnreferencedBlob(ArchiveDbContext db, Blob blob, MediaRevisionId? pendingRepoint = null)
    {
        var references = db.InAccount<MediaAcquisition>(Scope(blob)).Where(row => row.BlobId == blob.Id);
        if (pendingRepoint is { } leaving)
            references = references.Where(row => row.MediaId != leaving);
        if (references.Any())
            return;
        blob.Retired = true;
        blob.Canonical = null;
    }

    public void RejectCanonicalOriginal(AccountArchive scope, OriginalContentIdentity identity, MediaManifest expected, bool missing) =>
        Write(db => RejectCanonicalOriginal(db, scope, identity, expected, missing));

    public void RejectCanonicalOriginal(LiveCaptureAuthority authority, OriginalContentIdentity identity, MediaManifest expected, bool missing) =>
        Write(db =>
        {
            if (HasAuthority(db, authority))
                RejectCanonicalOriginal(db, authority.Scope, identity, expected, missing);
        });

    private void RejectCanonicalOriginal(ArchiveDbContext db, AccountArchive scope, OriginalContentIdentity identity,
        MediaManifest expected, bool missing)
    {
        var blob = FindCanonicalBlob(db, scope, identity);
        if (blob is null || blob.StorageKey != expected.Key)
            return;
        var references = db.InAccount<MediaAcquisition>(scope).Where(row =>
            row.BlobId == blob.Id && row.Phase == MediaRecoveryPhase.Available && !row.Damaged).ToList();
        UpdateSharedRepairState(db, scope, blob, references, missing, verified: false);
    }

    public IReadOnlyList<RetiredOriginal> ReadRetiredOriginals(AccountArchive? scope, long after, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return _database.Read(db =>
        {
            var blobs = scope is null ? db.Set<Blob>() : db.InAccount<Blob>(scope);
            var cursor = new BlobId(after);
            return blobs.Where(row => row.Retired && row.Id > cursor &&
                    !db.Set<MediaAcquisition>().Any(reference => reference.WorkspaceId == row.WorkspaceId &&
                        reference.AccountId == row.AccountId && reference.BlobId == row.Id))
                .OrderBy(row => row.Id).Take(limit).ToArray()
                .Select(row => new RetiredOriginal(Scope(row), row.Id.Value, row.StorageKey)).ToArray();
        });
    }

    public bool CompleteRetiredOriginal(RetiredOriginal original) => _database.Write(db =>
    {
        var id = new BlobId(original.Blob);
        var blob = db.InAccount<Blob>(original.Scope).SingleOrDefault(row =>
            row.Id == id && row.Retired && row.StorageKey == original.Key);
        if (blob is null)
            return false;
        if (db.InAccount<MediaAcquisition>(original.Scope).Any(row => row.BlobId == id))
            throw new InvalidDataException("A retired original still has retained references.");
        db.InAccount<VerifiedChunk>(original.Scope).Where(row => row.BlobId == id).ExecuteDelete();
        db.Remove(blob);
        return true;
    });
}
