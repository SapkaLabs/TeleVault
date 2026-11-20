namespace TeleVault.Worker.Storage;

internal static class WindowsArchiveWriterLease
{
    internal static Mutex? Acquire(ArchiveIdentity identity)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        // The named object's lifetime is the lease. Closing its handle needs no owning thread.
        var lease = new Mutex(initiallyOwned: false, $@"Global\TeleVault.ArchiveWriter.{identity.Value}", out bool created);
        if (created)
            return lease;

        lease.Dispose();
        throw new IOException("Another TeleVault writer has this archive identity open.");
    }
}
