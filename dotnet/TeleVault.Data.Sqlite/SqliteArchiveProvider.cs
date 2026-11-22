using TeleVault.Platform;

namespace TeleVault.Worker.Storage;

internal sealed class SqliteArchiveProvider(IArchiveWriterLease lease) : IArchiveMetadataProvider
{
    public IArchiveMetadata Open(string directory, ArchiveIdentity identity, bool create) =>
        SqliteArchiveMetadata.Open(directory, identity, create, lease);

    public void VerifyOfflineSnapshot(string directory, ArchiveIdentity identity, Func<IBinaryStore> openStore) =>
        SqliteArchiveMetadata.VerifyOfflineSnapshot(directory, identity, openStore);
}
