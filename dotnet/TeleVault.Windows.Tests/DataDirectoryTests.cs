using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Platform.Windows;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class DataDirectoryTests
{
    [TestMethod]
    public void ExistingEmptyFolderCanBeMountedMovedAndReopenedWithItsOriginalIdentity()
    {
        var parent = Directory.CreateTempSubdirectory("TeleVault-directory-");
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(parent.FullName, "source")).FullName;
            var data = DataDirectory.Open(source);
            Assert.AreEqual("televault.localhost", data.ReadViewerAddress().Host);
            Assert.AreEqual(50905, data.ReadViewerAddress().Port);
            var address = data.SaveViewerAddress("  My-Viewer.LocalHost  ", 52001);
            Assert.AreEqual("my-viewer.localhost", address.Host);
            Assert.ThrowsExactly<InvalidDataException>(() => data.SaveViewerAddress("example.test", 52001));
            Assert.ThrowsExactly<InvalidDataException>(() => data.SaveViewerAddress("https://viewer.localhost", 52001));
            Assert.ThrowsExactly<InvalidDataException>(() => data.SaveViewerAddress("viewer.localhost", 0));
            data.SaveLogLevel("WARN");
            using (var mounted = Archive(data).Open())
                mounted.Metadata.CreateTelegramAccount(1, "Synthetic account");

            foreach (string entry in new[] { "config.json", "database/archive.sqlite3", "database/store.id", "media/media.id" })
                Assert.IsTrue(File.Exists(Path.Combine(source, entry)), entry);
            Assert.IsTrue(Directory.Exists(data.Logs));
            Assert.IsTrue(Directory.Exists(data.Secrets));
            string destination = Path.Combine(parent.FullName, "relocated");
            Directory.Move(source, destination);
            var moved = DataDirectory.Open(destination);
            Assert.AreEqual("WARN", moved.LogLevel);
            Assert.AreEqual(address, moved.ReadViewerAddress());
            using (var reopened = Archive(moved).Open())
                Assert.AreEqual("Synthetic account", reopened.Metadata.ReadTelegramSetup(1).Accounts.Single().Name);

            File.Delete(Path.Combine(moved.Database, "archive.sqlite3"));
            Assert.ThrowsExactly<InvalidDataException>(() => Archive(moved).Open());
        }
        finally { parent.Delete(recursive: true); }
    }

    [TestMethod]
    public void MissingFolderIsCreatedAndForeignContentsAndInvalidConfigArePreserved()
    {
        var parent = Directory.CreateTempSubdirectory("TeleVault-directory-");
        try
        {
            var data = DataDirectory.Open(Path.Combine(parent.FullName, "new"));
            Assert.IsTrue(File.Exists(Path.Combine(data.Root, "config.json")));
            Assert.ThrowsExactly<IOException>(() => DataDirectory.Open(parent.FullName));
            Assert.ThrowsExactly<ArgumentException>(() => DataDirectory.Open("relative"));
            string config = Path.Combine(data.Root, "config.json");
            File.WriteAllText(config, "invalid");
            Assert.ThrowsExactly<InvalidDataException>(() => DataDirectory.Open(data.Root));
            Assert.AreEqual("invalid", File.ReadAllText(config));
        }
        finally { parent.Delete(recursive: true); }
    }

    private static LocalArchive Archive(DataDirectory data) =>
        new(data, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
}
