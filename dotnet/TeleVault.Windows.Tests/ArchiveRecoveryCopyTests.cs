using System.Runtime.Versioning;
using TeleVault.Platform.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class ArchiveRecoveryCopyTests
{
    private static ArchiveRecoveryCopy Recovery
    {
        get
        {
            var lease = new WindowsArchiveWriterLease();
            return new ArchiveRecoveryCopy(new WindowsArchiveFiles(), lease, new SqliteArchiveProvider(lease));
        }
    }
    private static readonly ArchiveIdentity Identity = new("0123456789abcdef0123456789abcdef");

    [TestMethod]
    public void VerifiedCopyPreservesSourceAndCanResumeAfterAnInterruptedFile()
    {
        using var fixture = new RecoveryFixture();
        string originalDatabase = Path.Combine(fixture.Source, "archive.sqlite3");
        byte[] originalBytes = File.ReadAllBytes(originalDatabase);
        Assert.AreEqual(fixture.Target, Recovery.Create(fixture.Source, fixture.Target, Identity));
        Assert.AreEqual(fixture.Target, Recovery.Create(fixture.Source, fixture.Target, Identity));

        string staging = fixture.Target + ".copying-" + Identity.Value;
        Directory.Move(fixture.Target, staging);
        string partialSource = Path.Combine(staging, "archive.sqlite3");
        File.Delete(partialSource);
        File.WriteAllText(partialSource + ".part", "synthetic partial copy");
        Assert.AreEqual(fixture.Target, Recovery.Create(fixture.Source, fixture.Target, Identity));

        CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(originalDatabase));
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Target, "media", "media.id")));
        using (var reopened = SqliteArchiveDatabase.Open(fixture.Target, Identity, create: false, new WindowsArchiveWriterLease()))
        {
            Assert.AreEqual(8, reopened.ReadLiveResume(new AccountArchive(1, 11)).Receipt);
            Assert.AreEqual((byte)42, reopened.ReadLiveResume(new AccountArchive(1, 11)).Position.Single());
            Assert.ThrowsExactly<IOException>(() =>
                SqliteArchiveDatabase.Open(fixture.Source, Identity, create: false, new WindowsArchiveWriterLease()).Dispose());
            Assert.ThrowsExactly<IOException>(() => Recovery.Create(fixture.Source, fixture.Target, Identity));
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(originalDatabase));
        }

        using var source = SqliteArchiveDatabase.Open(fixture.Source, Identity, create: false, new WindowsArchiveWriterLease());
        Assert.AreEqual(8, source.ReadLiveResume(new AccountArchive(1, 11)).Receipt);
    }

    [TestMethod]
    public void DetectsWrongIdentityAndNeverPublishesACopy()
    {
        using var fixture = new RecoveryFixture();
        var wrong = new ArchiveIdentity("ffffffffffffffffffffffffffffffff");
        Assert.ThrowsExactly<InvalidDataException>(() => Recovery.Create(fixture.Source, fixture.Target, wrong));
        Assert.IsFalse(Directory.Exists(fixture.Target));
    }

    [TestMethod]
    public void RejectsAnExistingNonprivateStagingDirectoryBeforeWritingArchiveData()
    {
        using var fixture = new RecoveryFixture();
        string staging = fixture.Target + ".copying-" + Identity.Value;
        Directory.CreateDirectory(staging);

        Assert.ThrowsExactly<UnauthorizedAccessException>(() => Recovery.Create(fixture.Source, fixture.Target, Identity));
        Assert.IsEmpty(Directory.GetFileSystemEntries(staging));
        Assert.IsFalse(Directory.Exists(fixture.Target));
    }

    [TestMethod]
    public void ArchiveMustBeStoppedAndExistingDestinationMustMatch()
    {
        using var fixture = new RecoveryFixture();
        using (var active = SqliteArchiveDatabase.Open(fixture.Source, Identity, create: false, new WindowsArchiveWriterLease()))
        {
            Assert.ThrowsExactly<IOException>(() => Recovery.Create(fixture.Source, fixture.Target, Identity));
            Assert.IsFalse(Directory.Exists(fixture.Target));
        }

        Recovery.Create(fixture.Source, fixture.Target, Identity);
        string destinationDatabase = Path.Combine(fixture.Target, "archive.sqlite3");
        File.AppendAllText(destinationDatabase, "synthetic change");
        long changedLength = new FileInfo(destinationDatabase).Length;
        Assert.ThrowsExactly<InvalidDataException>(() => Recovery.Create(fixture.Source, fixture.Target, Identity));
        Assert.AreEqual(changedLength, new FileInfo(destinationDatabase).Length);
    }

    private sealed class RecoveryFixture : IDisposable
    {
        private readonly DirectoryInfo _root;

        internal RecoveryFixture()
        {
            if (!OperatingSystem.IsWindows())
                Assert.Inconclusive("The offline copy adapter requires Windows and a local NTFS drive.");

            _root = Directory.CreateTempSubdirectory("TeleVault-recovery-");
            Directory.CreateDirectory(Source);
            using var metadata = SqliteArchiveDatabase.Open(Source, Identity, create: true, new WindowsArchiveWriterLease());
            LocalMediaStore.Open(Source, Identity, create: true, new WindowsArchiveFiles());
            using var fixture = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(Source, "archive.sqlite3"),
                Pooling = false,
            }.ToString());
            fixture.Open();
            using var seed = fixture.CreateCommand();
            seed.CommandText = """
                INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName) VALUES (1, 11, 'Synthetic account', 'synthetic account');
                UPDATE ArchiveStore SET MediaInitialized = 1;
                INSERT INTO SourceCheckpoint (WorkspaceId, AccountId, Receipt, Position, ProtectedPeers, Connection, Generation)
                VALUES (1, 11, 8, X'2A', X'', 2, 1);
                """;
            seed.ExecuteNonQuery();
        }

        internal string Source => Path.Combine(_root.FullName, "source");
        internal string Target => Path.Combine(_root.FullName, "copy");

        public void Dispose() => _root.Delete(recursive: true);
    }
}
