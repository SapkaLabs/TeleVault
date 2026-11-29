namespace TeleVault.Worker.Storage;

internal interface IBinaryStore
{
    long AvailableBytes { get; }
    void Stage(MediaObjectKey key, MediaChunk chunk, ReadOnlySpan<byte> bytes);
    void Publish(MediaManifest manifest);
    void VerifyPublished(MediaManifest manifest);
    void VerifyRecovery(MediaManifest manifest, MediaRecoveryPhase phase);
    void MoveVerifiedStage(MediaObjectKey key, long length);
    void VerifyTransferChunk(MediaObjectKey key, long length, MediaChunk? chunk, bool published);
    IPublishedOriginal OpenPublishedOriginal(MediaObjectKey key, long length);
    IDisposable? HoldOriginalObject(MediaObjectKey key) => null;
    OriginalFileRemoval DeleteRetiredOriginal(MediaObjectKey key) => throw new NotSupportedException();
    void DeleteErasedObject(MediaObjectKey key);
    Task CopyPublishedRangeAsync(MediaManifest manifest, long start, long length, Stream destination, CancellationToken cancellationToken);
}

internal interface IPublishedOriginal : IDisposable
{
    void ReadVerified(MediaChunk chunk, Span<byte> destination);
}

internal interface ILocalPublishedOriginal : IPublishedOriginal
{
    string ManagedPath { get; }
}
