using TeleVault.Application;
using TeleVault.Contracts;

namespace TeleVault.Worker.Storage;

internal sealed class ArchiveOriginals(IArchiveOriginals metadata, IBinaryStore binaryStore)
{
    internal bool Publish(Principal principal, MediaPublication claim, MediaManifest manifest)
    {
        var authority = new LiveCaptureAuthority(claim.Scope, claim.Generation, claim.PolicyRevision, claim.ControlRevision);
        AccessAdmission.InRuntime(principal, authority, () => true);
        binaryStore.Publish(manifest);
        return AccessAdmission.InRuntime(principal, authority, () => metadata.TryAttachPublishedOriginal(claim, manifest));
    }

    /// <summary>Copies bytes only for an available original in the caller's authorized account archive.</summary>
    internal async Task<bool> CopyRangeAsync(
        Principal principal, AccountArchive scope, MediaRevisionId revision, long start, long length,
        Stream destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var original = AccessAdmission.InAccount(principal, scope, () => metadata.FindAvailableOriginal(scope, revision));
            if (original is null)
                return false;
            using var grant = principal.OpenStream();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, grant.Revoked);
            await binaryStore.CopyPublishedRangeAsync(original, start, length, destination, stopped.Token)
                .ConfigureAwait(false);
            return true;
        }
        catch (KeyNotFoundException) { return false; }
        catch (Exception error) when ((error is FileNotFoundException or InvalidDataException) && OriginalOperations.VolumeAvailable(binaryStore))
        {
            AccessAdmission.InAccount(principal, scope, () =>
            {
                metadata.MarkOriginalDamaged(scope, revision, error is FileNotFoundException);
                return true;
            });
            throw;
        }
    }
}
