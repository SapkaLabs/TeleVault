using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using TeleVault.Application;
using TeleVault.Contracts;

namespace TeleVault.Worker.Storage;

internal sealed class SharedOriginals(IArchiveOriginals archive, IBinaryStore store)
{
    internal bool Commit(Principal principal, ArchiveMediaTransfer transfer, CancellationToken cancellationToken)
    {
        var manifest = archive.ReadOriginalTransferManifest(transfer);
        return manifest is null
            ? archive.IsOriginalPublicationAcknowledged(transfer)
            : Attach(transfer.Authority, manifest, proof => AccessAdmission.InRuntime(principal, transfer.Authority,
                () => archive.CommitVerifiedOriginal(transfer, proof)), cancellationToken);
    }

    internal bool Publish(Principal principal, MediaPublication claim, MediaManifest manifest)
    {
        var authority = new LiveCaptureAuthority(claim.Scope, claim.Generation, claim.PolicyRevision, claim.ControlRevision);
        using var held = store.HoldOriginalObject(manifest.Key);
        if (AccessAdmission.InRuntime(principal, authority, () => archive.IsOriginalPublicationAcknowledged(claim, manifest)))
            return true;
        if (!AccessAdmission.InRuntime(principal, authority, () => archive.CanPublishDetachedOriginal(claim, manifest)))
            return AccessAdmission.InRuntime(principal, authority, () => archive.IsOriginalPublicationAcknowledged(claim, manifest));
        store.Publish(manifest);
        return Attach(authority, manifest, proof => AccessAdmission.InRuntime(principal, authority,
            () => archive.CommitVerifiedOriginal(claim, proof)), CancellationToken.None);
    }

    private bool Attach(LiveCaptureAuthority authority, MediaManifest source,
        Func<VerifiedOriginalPublication, OriginalPublicationResult> commit, CancellationToken cancellationToken)
    {
        using var verified = Verify(store, source, cancellationToken);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = archive.FindCanonicalOriginal(authority.Scope, verified.Content);
            using var survivor = candidate is not null && candidate.Key != source.Key
                ? VerifyCandidate(authority, candidate, verified.Content, cancellationToken) : null;

            switch (commit(new(source, verified.Content, survivor is null ? null : candidate!.Manifest)))
            {
                case OriginalPublicationResult.Attached: return true;
                case OriginalPublicationResult.Superseded: return false;
                case OriginalPublicationResult.CanonicalChanged: break;
                default: throw new InvalidOperationException("Unexpected verified publication result.");
            }
        }
    }

    private VerifiedOriginalFile? VerifyCandidate(LiveCaptureAuthority authority, CanonicalOriginal candidate,
        OriginalContentIdentity content, CancellationToken cancellationToken)
    {
        if (candidate.Manifest is not { } manifest)
        {
            archive.RejectCanonicalOriginal(authority, content, candidate, missing: false);
            return null;
        }
        try
        {
            var file = Verify(store, manifest, cancellationToken);
            if (file.Content.Matches(content))
                return file;
            file.Dispose();
            archive.RejectCanonicalOriginal(authority, content, candidate, missing: false);
        }
        catch (Exception error) when (error is FileNotFoundException or InvalidDataException or EndOfStreamException &&
            OriginalOperations.VolumeAvailable(store))
        {
            archive.RejectCanonicalOriginal(authority, content, candidate, missing: error is FileNotFoundException);
        }
        return null;
    }

    internal static VerifiedOriginalFile Verify(IBinaryStore store, MediaManifest manifest, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = store.OpenPublishedOriginal(manifest.Key, manifest.Length);
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
            try
            {
                foreach (var chunk in manifest.Chunks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Span<byte> bytes = buffer.AsSpan(0, chunk.Length);
                    file.ReadVerified(chunk, bytes);
                    digest.AppendData(bytes);
                }
                return new(file, new(manifest.Length, ImmutableArray.Create(digest.GetHashAndReset())));
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal OriginalReclaimPage Reclaim(AccountArchive? scope, long after, int limit, CancellationToken cancellationToken,
        Principal? owner = null)
    {
        var originals = Admit(() => archive.ReadRetiredOriginals(scope, after, limit));
        int deferred = 0;
        int paths = 0;
        long bytes = 0;
        foreach (var original in originals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            after = original.Blob;
            Admit(() => true);
            OriginalFileRemoval removed;
            try { removed = store.DeleteRetiredOriginal(original.Key); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                deferred++;
                continue;
            }
            paths += removed.Paths;
            bytes += removed.Bytes;
            if (removed.Complete)
                Admit(() => archive.CompleteRetiredOriginal(original));
            else
                deferred++;
        }
        return new(after, originals.Count, deferred, paths, bytes);

        T Admit<T>(Func<T> action) => owner is null
            ? action() : AccessAdmission.InAccount(owner, scope!, action, WorkspaceRole.Owner);
    }

    internal sealed class VerifiedOriginalFile(IPublishedOriginal file, OriginalContentIdentity content) : IDisposable
    {
        internal OriginalContentIdentity Content => content;
        public void Dispose() => file.Dispose();
    }
}
