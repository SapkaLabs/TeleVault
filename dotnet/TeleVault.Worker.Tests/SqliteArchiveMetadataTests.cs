using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class SqliteArchiveMetadataTests
{
    [TestMethod]
    public void FreshArchiveIsCompatibleWithTheDeclaredRuntime()
    {
        using var temporary = new TemporaryArchive();
        using var archive = SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: true);

        var runtime = archive.ReadRuntime();
        Assert.AreEqual("wal", runtime.JournalMode);
        Assert.AreEqual(2L, runtime.Synchronous);
        Assert.IsTrue(runtime.ForeignKeys);
        Assert.IsTrue(runtime.Fts5);
        Assert.IsTrue(Version.TryParse(runtime.Version, out _));
        Assert.AreEqual(temporary.Identity.Value, File.ReadAllText(Path.Combine(temporary.Root, "store.id")));
    }

    [TestMethod]
    public void OpensExistingArchiveWithoutResettingCheckpoint()
    {
        using var temporary = new TemporaryArchive();
        using (SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: true)) { }
        using (var connection = OpenDatabase(temporary))
        {
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO accounts VALUES (1, 11, 'synthetic account');
                INSERT INTO capture_live (workspace_id, account_id, receipt, position) VALUES (1, 11, 27, X'1122');
                """;
            seed.ExecuteNonQuery();
        }

        using var archive = SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: false);
        using var inspect = OpenDatabase(temporary);
        using var command = inspect.CreateCommand();
        command.CommandText = "SELECT hex(position) FROM capture_live WHERE workspace_id = 1 AND account_id = 11";
        Assert.AreEqual("1122", command.ExecuteScalar());
    }

    [TestMethod]
    public void RefusesFutureSchemaWithoutChangingDatabase()
    {
        using var temporary = new TemporaryArchive();
        using (SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: true)) { }
        using (var connection = OpenDatabase(temporary))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 999";
            command.ExecuteNonQuery();
        }

        byte[] before = File.ReadAllBytes(temporary.Database);
        Assert.ThrowsExactly<InvalidDataException>(
            () => SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: false));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(temporary.Database));
    }

    [TestMethod]
    public void PreviouslyConfiguredArchiveDoesNotRecreateMissingDatabase()
    {
        using var temporary = new TemporaryArchive();
        Assert.ThrowsExactly<InvalidDataException>(
            () => SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: false));
        Assert.IsFalse(File.Exists(temporary.Database));
        Assert.IsFalse(File.Exists(Path.Combine(temporary.Root, "writer.lock")));
    }

    [TestMethod]
    public void InitialSetupCanRetryAfterWritingTheStoreMarker()
    {
        using var temporary = new TemporaryArchive();
        File.WriteAllText(Path.Combine(temporary.Root, "store.id"), temporary.Identity.Value);

        Assert.ThrowsExactly<InvalidDataException>(
            () => SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: false));
        using var archive = SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: true);
        Assert.IsTrue(archive.ReadRuntime().Fts5);
    }

    [TestMethod]
    public void ExistingArchiveCannotHaveTwoConcurrentWriters()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows writer-lock interoperability test.");

        using var temporary = new TemporaryArchive();
        using var archive = SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: true);
        Assert.ThrowsExactly<IOException>(
            () => SqliteArchiveMetadata.Open(temporary.Root, temporary.Identity, create: false));
    }

    private static SqliteConnection OpenDatabase(TemporaryArchive temporary)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = temporary.Database,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private sealed class TemporaryArchive : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("TeleVault-storage-").FullName;
        public string Database => Path.Combine(Root, "archive.sqlite3");
        public ArchiveIdentity Identity { get; } = new("0123456789abcdef0123456789abcdef");

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
