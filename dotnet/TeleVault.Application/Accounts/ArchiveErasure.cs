using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal enum ArchiveErasureResult { Complete, CleanupPending }

internal sealed class ArchiveErasure(IArchiveMetadata archive, IBinaryStore media, PreparedChatExports exports)
{
    private const int FileBatchSize = 256;

    internal ArchiveErasureResult Delete(Principal principal, AccountArchive scope, long revision, string confirmation,
        CancellationToken cancellation)
    {
        AccessAdmission.InAccount(principal, scope, () => true, WorkspaceRole.Owner);
        return exports.DuringArchiveFileMaintenance(scope, () =>
        {
            cancellation.ThrowIfCancellationRequested();
            AccessAdmission.InAccount(principal, scope, () =>
            {
                archive.BeginArchiveErasure(scope, principal.ApplicationUser, revision, confirmation);
                return true;
            }, WorkspaceRole.Owner);
            exports.DiscardForErasedArchive(scope);

            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var files = archive.ReadArchiveErasureFiles(scope, FileBatchSize);
                if (files.Count == 0)
                    return ArchiveErasureResult.Complete;

                var removed = new List<MediaObjectKey>(files.Count);
                foreach (var key in files)
                {
                    cancellation.ThrowIfCancellationRequested();
                    try
                    {
                        media.DeleteErasedObject(key);
                        removed.Add(key);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // A missing volume or an open original can defer cleanup. The remaining keys survive restart.
                    }
                }
                if (removed.Count != 0)
                    archive.CompleteArchiveErasureFiles(scope, removed);
                if (removed.Count != files.Count)
                    return ArchiveErasureResult.CleanupPending;
            }
        });
    }
}
