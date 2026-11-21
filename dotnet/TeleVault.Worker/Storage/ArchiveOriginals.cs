namespace TeleVault.Worker.Storage;

internal interface IArchiveOriginals
{
    MediaManifest? FindAvailableOriginal(AccountArchive scope, MediaRevisionId revision);
    bool TryAttachPublishedOriginal(MediaPublication claim, MediaManifest manifest);
    void MarkOriginalDamaged(AccountArchive scope, MediaRevisionId revision);
}

internal sealed record AccountArchive
{
    internal AccountArchive(long workspaceId, long accountId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(accountId);
        WorkspaceId = workspaceId;
        AccountId = accountId;
    }

    internal long WorkspaceId { get; }
    internal long AccountId { get; }
}

internal readonly record struct MediaRevisionId
{
    internal MediaRevisionId(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    internal long Value { get; }
}

internal sealed record MediaPublication(
    AccountArchive Scope, MediaRevisionId Revision, long JobId, long AttemptId, string ProcessEpoch,
    long Generation, long PolicyRevision, long ControlRevision);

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
