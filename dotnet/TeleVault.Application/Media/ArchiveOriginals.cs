using TeleVault.Application;
using TeleVault.Contracts;

namespace TeleVault.Worker.Storage;

internal sealed class ArchiveOriginals(IArchiveOriginals metadata, IBinaryStore binaryStore)
{
    internal bool Publish(Principal principal, MediaPublication claim, MediaManifest manifest) =>
        new SharedOriginals(metadata, binaryStore).Publish(principal, claim, manifest);

    /// <summary>Copies bytes only for an available original in the caller's authorized account archive.</summary>
    internal async Task<bool> CopyRangeAsync(
        Principal principal, AccountArchive scope, MediaRevisionId revision, long start, long length,
        Stream destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MediaManifest? original = null;
        try
        {
            original = AccessAdmission.InAccount(principal, scope, () => metadata.FindAvailableOriginal(scope, revision));
            if (original is null)
                return false;
            using var grant = principal.OpenStream();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, grant.Revoked);
            await binaryStore.CopyPublishedRangeAsync(original, start, length, destination, stopped.Token)
                .ConfigureAwait(false);
            return true;
        }
        catch (KeyNotFoundException) { return false; }
        catch (Exception error) when (original is not null && (error is FileNotFoundException or InvalidDataException) &&
            OriginalOperations.VolumeAvailable(binaryStore))
        {
            AccessAdmission.InAccount(principal, scope, () =>
            {
                metadata.MarkOriginalDamaged(scope, revision, error is FileNotFoundException,
                    new(original.Key, original.Length, original.Digest, null, null, original.VerificationRevision));
                return true;
            });
            throw;
        }
    }
}
