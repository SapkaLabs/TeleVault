namespace TeleVault.Worker.Storage;

internal interface IArchiveOriginals
{
    MediaManifest? FindAvailableOriginal(AccountArchive scope, MediaRevisionId revision);
    bool TryAttachPublishedOriginal(MediaPublication claim, MediaManifest manifest);
    OriginalPublicationResult CommitVerifiedOriginal(MediaPublication claim, VerifiedOriginalPublication proof);
    OriginalPublicationResult CommitVerifiedOriginal(ArchiveMediaTransfer transfer, VerifiedOriginalPublication proof);
    bool IsOriginalPublicationAcknowledged(MediaPublication claim, MediaManifest manifest);
    bool IsOriginalPublicationAcknowledged(ArchiveMediaTransfer transfer);
    bool IsMediaTransferCurrent(ArchiveMediaTransfer transfer);
    bool CanPublishDetachedOriginal(MediaPublication claim, MediaManifest manifest);
    MediaManifest? ReadOriginalTransferManifest(ArchiveMediaTransfer transfer);
    CanonicalOriginal? FindCanonicalOriginal(AccountArchive scope, OriginalContentIdentity identity);
    void RejectCanonicalOriginal(AccountArchive scope, OriginalContentIdentity identity, CanonicalOriginal expected, bool missing);
    void RejectCanonicalOriginal(LiveCaptureAuthority authority, OriginalContentIdentity identity, CanonicalOriginal expected, bool missing);
    IReadOnlyList<RetiredOriginal> ReadRetiredOriginals(AccountArchive? scope, long after, int limit);
    bool CompleteRetiredOriginal(RetiredOriginal original);
    void MarkOriginalDamaged(AccountArchive scope, MediaRevisionId revision, bool originalMissing = false, ReaderOriginal? expected = null);
}
