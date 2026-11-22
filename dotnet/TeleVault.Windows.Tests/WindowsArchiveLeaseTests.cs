using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Platform.Windows;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class WindowsArchiveLeaseTests
{
    [TestMethod]
    public void ExistingArchiveCannotHaveTwoConcurrentWriters()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows writer-lock interoperability test.");

        var directory = Directory.CreateTempSubdirectory("TeleVault-storage-");
        try
        {
            var identity = new ArchiveIdentity("0123456789abcdef0123456789abcdef");
            var lease = new WindowsArchiveWriterLease();
            using var archive = SqliteArchiveMetadata.Open(directory.FullName, identity, create: true, lease);
            Assert.ThrowsExactly<IOException>(() =>
                SqliteArchiveMetadata.Open(directory.FullName, identity, create: false, lease));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
