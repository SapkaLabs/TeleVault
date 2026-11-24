namespace TeleVault.Worker.Storage;

internal interface IArchiveMetadataProvider
{
    IArchiveMetadata Open(string directory, ArchiveIdentity identity, bool create);
    void VerifyOfflineSnapshot(string directory, ArchiveIdentity identity, Func<IBinaryStore> openStore);
}
