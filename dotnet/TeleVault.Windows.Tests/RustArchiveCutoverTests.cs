using System.Runtime.Versioning;
using TeleVault.Platform.Windows;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class RustArchiveCutoverTests
{
    [TestMethod]
    public async Task CopiesRustArchiveWithWalAndReadsItsOriginalFromTheVerifiedDestination()
    {
        string? source = Environment.GetEnvironmentVariable("TELEVAULT_RUST_REFERENCE_ARCHIVE");
        if (string.IsNullOrEmpty(source))
            Assert.Inconclusive("Set TELEVAULT_RUST_REFERENCE_ARCHIVE to the synthetic Rust recovery fixture.");

        var identity = new ArchiveIdentity(File.ReadAllText(Path.Combine(source!, "store.id")));
        using var root = new TemporaryDestination();
        string[] tracked = new[] { "store.id", "archive.sqlite3", "archive.sqlite3-wal" }
            .Select(name => Path.Combine(source!, name)).ToArray();
        Assert.IsTrue(File.Exists(tracked[2]), "Use the uncheckpointed Rust fixture so this test exercises WAL preservation.");
        byte[][] before = tracked.Select(HashFile).ToArray();

        var lease = new WindowsArchiveWriterLease();
        string destination = new ArchiveRecoveryCopy(new WindowsArchiveFiles(), lease, new SqliteArchiveProvider(lease))
            .Create(source!, root.PathToCopy, identity);
        string[] facts = ReadArchiveFacts(source!);
        CollectionAssert.AreEqual(facts, ReadArchiveFacts(destination));
        Assert.AreEqual("6,1,1", facts[3]);

        using (var reopened = SqliteArchiveMetadata.Open(destination, identity, create: false))
        {
            var scope = new AccountArchive(1, 1);
            var checkpoint = reopened.ReadLiveResume(scope);
            Assert.AreEqual(6L, checkpoint.Receipt);
            CollectionAssert.AreEqual(new byte[] { 6 }, checkpoint.Position.ToArray());
            Assert.IsTrue(reopened.ReadRuntime().Fts5);

            var originals = new ArchiveOriginals(reopened, LocalMediaStore.Open(destination, identity, create: false, new WindowsArchiveFiles()));
            using var stream = new MemoryStream();
            Assert.IsTrue(await originals.CopyRangeAsync(PrincipalFixture.Local(1),
                scope, new MediaRevisionId(1), 0, 52, stream, CancellationToken.None));
            CollectionAssert.AreEqual("synthetic original for offline storage qualification"u8.ToArray(), stream.ToArray());
            Assert.IsFalse(await originals.CopyRangeAsync(PrincipalFixture.Local(1),
                new AccountArchive(1, 2), new MediaRevisionId(1), 0, 1, Stream.Null, CancellationToken.None));

            reopened.RequireFreshAuthorization();
            reopened.RequireFreshAuthorization();
            Assert.AreEqual(6L, reopened.ReadLiveResume(scope).Receipt);
        }

        AssertRestoredIdentity(destination);
        string[] restored = ReadArchiveFacts(destination);
        foreach (int index in new[] { 0, 1, 3, 4, 5, 6, 7, 8 })
            Assert.AreEqual(facts[index], restored[index], "Fencing changed retained archive data.");

        for (int index = 0; index < tracked.Length; index++)
            CollectionAssert.AreEqual(before[index], HashFile(tracked[index]), "Cutover modified the stopped source bytes.");
    }

    private static void AssertRestoredIdentity(string directory)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "archive.sqlite3"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT json_extract(authorization, '$.telegram_user'), json_extract(authorization, '$.generation'),
                json_extract(authorization, '$.phase.problem.kind'), json_extract(authorization, '$.registration')
            FROM telegram_accounts WHERE workspace_id = 1 AND account_id = 1
            """;
        using (var row = command.ExecuteReader())
        {
            Assert.IsTrue(row.Read());
            Assert.AreEqual(61L, row.GetInt64(0));
            Assert.AreEqual(2L, row.GetInt64(1));
            Assert.AreEqual("fresh_login_required", row.GetString(2));
            Assert.IsTrue(row.IsDBNull(3));
        }

        command.CommandText = "SELECT count(*) FROM work_account WHERE source_enabled";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT count(*) FROM telegram_registration";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    private static string[] ReadArchiveFacts(string directory)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "archive.sqlite3"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        string[] statements =
        [
            "SELECT group_concat(workspace_id || ':' || id || ':' || name) FROM (SELECT * FROM accounts ORDER BY workspace_id, id)",
            "SELECT group_concat(workspace_id || ':' || account_id || ':' || id || ':' || selected) FROM (SELECT * FROM chats ORDER BY workspace_id, account_id, id)",
            "SELECT group_concat(workspace_id || ':' || account_id || ':' || generation || ':' || paused) FROM (SELECT * FROM work_account ORDER BY workspace_id, account_id)",
            "SELECT group_concat(receipt) FROM (SELECT * FROM capture_live ORDER BY workspace_id, account_id)",
            "SELECT group_concat(hex(position)) FROM (SELECT * FROM capture_live ORDER BY workspace_id, account_id)",
            "SELECT group_concat(workspace_id || ':' || account_id || ':' || chat_id || ':' || message_id || ':' || coalesce(body, '<deleted>')) FROM (SELECT * FROM captured_observation ORDER BY id)",
            "SELECT group_concat(media_id || ':' || object_key || ':' || hex(manifest) || ':' || phase) FROM (SELECT * FROM retained_original ORDER BY media_id)",
            "SELECT group_concat(id || ':' || kind || ':' || status || ':' || progress) FROM (SELECT * FROM archive_jobs ORDER BY id)",
            "SELECT count(*) FROM reader_message_fts WHERE reader_message_fts MATCH 'pebble'",
        ];
        return statements.Select(sql =>
        {
            command.CommandText = sql;
            return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }).ToArray();
    }

    private static byte[] HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return SHA256.HashData(file);
    }

    private sealed class TemporaryDestination : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-rust-cutover-");
        internal string PathToCopy => Path.Combine(_root.FullName, "cutover");
        public void Dispose() => _root.Delete(recursive: true);
    }
}
