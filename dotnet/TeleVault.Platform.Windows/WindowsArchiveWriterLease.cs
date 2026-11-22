using System.Runtime.Versioning;
using TeleVault.Worker.Storage;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsArchiveWriterLease : IArchiveWriterLease
{
    public IDisposable Acquire(ArchiveIdentity identity)
    {
        // The named object's lifetime is the lease. Closing its handle needs no owning thread.
        var lease = new Mutex(initiallyOwned: false, $@"Global\TeleVault.ArchiveWriter.{identity.Value}", out bool created);
        if (created)
            return lease;

        lease.Dispose();
        throw new IOException("Another TeleVault writer has this archive identity open.");
    }
}
