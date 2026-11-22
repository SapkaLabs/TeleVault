namespace TeleVault.Worker.Storage;

internal sealed class ArchiveOriginals(IArchiveOriginals metadata, IBinaryStore binaryStore)
{
    internal bool Publish(MediaPublication claim, MediaManifest manifest)
    {
        binaryStore.Publish(manifest);
        return metadata.TryAttachPublishedOriginal(claim, manifest);
    }

    /// <summary>Copies bytes only for an available original in the caller's authorized account archive.</summary>
    internal async Task<bool> CopyRangeAsync(
        AccountArchive scope, MediaRevisionId revision, long start, long length,
        Stream destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            MediaManifest? original = metadata.FindAvailableOriginal(scope, revision);
            if (original is null)
                return false;
            await binaryStore.CopyPublishedRangeAsync(original, start, length, destination, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or InvalidDataException)
        {
            metadata.MarkOriginalDamaged(scope, revision);
            throw;
        }
    }
}
