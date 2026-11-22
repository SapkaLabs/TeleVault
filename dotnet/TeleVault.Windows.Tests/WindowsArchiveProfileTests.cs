using TeleVault.Platform.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsArchiveProfileTests
{
    [TestMethod]
    public async Task WorkerOpensSavedArchiveAndRefusesToRecreateAMissingOne()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The desktop archive profile requires Windows NTFS.");

        using var scratch = new Scratch();
        string home = Path.Combine(scratch.Root.FullName, "profile");
        string original = Path.Combine(home, "archive");
        var profile = new WindowsArchiveProfile(home, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        await using var worker = new ArchiveWorkerHost(services => profile.RegisterArchive(services));

        await worker.StartAsync();
        Assert.IsTrue(File.Exists(Path.Combine(original, "archive.sqlite3")));
        Assert.IsTrue(File.Exists(Path.Combine(original, "media", "media.id")));
        Assert.ThrowsExactly<IOException>(() => profile.CopyArchive(Path.Combine(scratch.Root.FullName, "busy-copy"), select: false));

        await worker.StopAsync();
        Directory.Move(original, original + ".unavailable");
        await Assert.ThrowsExactlyAsync<DirectoryNotFoundException>(() => worker.StartAsync());
        Assert.IsFalse(Directory.Exists(original));

        Directory.Move(original + ".unavailable", original);
        await worker.StartAsync();
        await worker.StopAsync();
    }

    [TestMethod]
    public async Task OfflineCopyKeepsSelectionAndMoveSwitchesOnlyToTheVerifiedDirectory()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The desktop archive profile requires Windows NTFS.");

        using var scratch = new Scratch();
        string home = Path.Combine(scratch.Root.FullName, "profile");
        string original = Path.Combine(scratch.Root.FullName, "archive");
        string backup = Path.Combine(scratch.Root.FullName, "backup");
        string moved = Path.Combine(scratch.Root.FullName, "moved");
        var profile = new WindowsArchiveProfile(home, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        await using (var worker = new ArchiveWorkerHost(services => profile.RegisterArchive(services, original)))
        {
            await worker.StartAsync();
            await worker.StopAsync();
        }

        string locator = Path.Combine(home, "archive.locator");
        byte[] before = File.ReadAllBytes(locator);
        profile.CopyArchive(backup, select: false);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(locator));

        Directory.CreateDirectory(moved);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => profile.CopyArchive(moved, select: true));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(locator));

        Directory.Delete(moved);
        profile.CopyArchive(moved, select: true);
        using (var archive = profile.Open())
            Assert.IsTrue(archive.BinaryStore.AvailableBytes > 0);

        Assert.IsTrue(File.Exists(Path.Combine(original, "archive.sqlite3")));
        Assert.IsTrue(File.Exists(Path.Combine(moved, "archive.sqlite3")));
        Assert.AreEqual(File.ReadAllText(Path.Combine(original, "store.id")), File.ReadAllText(Path.Combine(moved, "store.id")));
        Assert.AreEqual(moved, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(locator))!["directory"]!.GetValue<string>());
    }

    [TestMethod]
    public void RestoredCopyCanBeSelectedInAFreshProfile()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The desktop archive profile requires Windows NTFS.");

        using var scratch = new Scratch();
        string home = Path.Combine(scratch.Root.FullName, "profile");
        string original = Path.Combine(scratch.Root.FullName, "original");
        string moved = Path.Combine(scratch.Root.FullName, "restored");
        var profile = new WindowsArchiveProfile(home, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        using (profile.Open(original)) { }

        var recoveryProfile = new WindowsArchiveProfile(Path.Combine(scratch.Root.FullName, "recovery-profile"), new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        recoveryProfile.RestoreArchive(original, moved);
        Assert.AreEqual(File.ReadAllText(Path.Combine(original, "store.id")), File.ReadAllText(Path.Combine(moved, "store.id")));
        using var recovered = recoveryProfile.Open();
        Assert.AreEqual(0L, recovered.Capture.ReadLiveResume(new AccountArchive(1, 1)).Receipt);
    }

    [TestMethod]
    public void InterruptedRestoreKeepsWorkerOfflineUntilVerifiedSelectionIsCommitted()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The desktop archive profile requires Windows NTFS.");

        using var scratch = new Scratch();
        string home = Path.Combine(scratch.Root.FullName, "profile");
        string original = Path.Combine(scratch.Root.FullName, "original");
        string recovered = Path.Combine(scratch.Root.FullName, "recovered");
        var profile = new WindowsArchiveProfile(home, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        using (profile.Open(original)) { }
        profile.CopyArchive(recovered, select: false);

        string journal = Path.Combine(home, "archive.restore");
        string journalContents = System.Text.Json.JsonSerializer.Serialize(new
        {
            Source = original,
            Destination = recovered,
            Identity = File.ReadAllText(Path.Combine(original, "store.id")),
        });
        File.WriteAllText(journal, journalContents);
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => profile.Open());
        StringAssert.Contains(failure.Message, "Resume the pending archive restore");

        profile.RestoreArchive(original, recovered);
        Assert.IsFalse(File.Exists(journal));

        // Simulate a loss of power after publishing the new locator but before deleting the journal.
        File.WriteAllText(journal, journalContents);
        Directory.Move(original, original + ".offline");
        using (profile.Open()) { }
        Assert.IsFalse(File.Exists(journal));
    }

    private sealed class Scratch : IDisposable
    {
        internal DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("TeleVault-profile-");
        public void Dispose() => Root.Delete(recursive: true);
    }
}
