namespace TeleVault.Worker.Storage;

internal interface IArchiveOriginals
{
    MediaManifest? FindAvailableOriginal(AccountArchive scope, MediaRevisionId revision);
    bool TryAttachPublishedOriginal(MediaPublication claim, MediaManifest manifest);
    void MarkOriginalDamaged(AccountArchive scope, MediaRevisionId revision, bool originalMissing = false, ReaderOriginal? expected = null);
}
