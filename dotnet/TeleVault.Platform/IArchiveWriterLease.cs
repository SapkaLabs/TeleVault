using TeleVault.Worker.Storage;

namespace TeleVault.Platform;

public interface IArchiveWriterLease
{
    IDisposable Acquire(ArchiveIdentity identity);
}
