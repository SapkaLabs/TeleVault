using System.Runtime.Versioning;
using TeleVault.Platform.Windows;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class LocalMediaStoreTests
{
    [TestMethod]
    public async Task ReopenRecoversVerifiedPublicationAndReadsOnlyRequestedBytes()
    {
        using var archive = new MediaArchive();
        var first = MediaChunk.FromBytes(0, "hello"u8);
        var second = MediaChunk.FromBytes(5, " world"u8);
        var manifest = new MediaManifest(MediaObjectKey.Create(), 11, [first, second]);
        archive.Store.Stage(manifest.Key, first, "hello"u8);
        archive.Store.Stage(manifest.Key, second, " world"u8);

        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() =>
            archive.Store.CopyPublishedRangeAsync(manifest, 3, 5, Stream.Null, CancellationToken.None));

        archive.Store.Publish(manifest);
        IBinaryStore reopened = LocalMediaStore.Open(archive.Root, archive.Identity, create: false, new WindowsArchiveFiles());
        reopened.Publish(manifest);
        using var range = new MemoryStream();
        await reopened.CopyPublishedRangeAsync(manifest, 3, 5, range, CancellationToken.None);
        CollectionAssert.AreEqual("lo wo"u8.ToArray(), range.ToArray());
        Assert.IsFalse(File.Exists(archive.StagePath(manifest.Key)));
    }

    [TestMethod]
    public void StageCanResumeAtLastCommittedOffsetAfterUncommittedWrites()
    {
        using var archive = new MediaArchive();
        var key = MediaObjectKey.Create();
        var prefix = MediaChunk.FromBytes(0, "prefix"u8);
        var resumed = MediaChunk.FromBytes(6, "suffix"u8);
        archive.Store.Stage(key, prefix, "prefix"u8);
        archive.Store.Stage(key, MediaChunk.FromBytes(6, "uncommitted"u8), "uncommitted"u8);
        archive.Store.Stage(key, resumed, "suffix"u8);
        archive.Store.Publish(new MediaManifest(key, 12, [prefix, resumed]));

        CollectionAssert.AreEqual("prefixsuffix"u8.ToArray(), File.ReadAllBytes(archive.OriginalPath(key)));
    }

    [TestMethod]
    public async Task RefusesCorruptAndConflictingOriginalsWithoutReplacingThem()
    {
        using var archive = new MediaArchive();
        var manifest = new MediaManifest(MediaObjectKey.Create(), 4, [MediaChunk.FromBytes(0, "data"u8)]);
        archive.Store.Stage(manifest.Key, manifest.Chunks[0], "data"u8);
        File.WriteAllText(archive.OriginalPath(manifest.Key), "bad!");

        Assert.ThrowsExactly<InvalidDataException>(() => archive.Store.Publish(manifest));
        Assert.AreEqual("bad!", File.ReadAllText(archive.OriginalPath(manifest.Key)));
        Assert.IsTrue(File.Exists(archive.StagePath(manifest.Key)));

        using var result = new MemoryStream();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            archive.Store.CopyPublishedRangeAsync(manifest, 1, 2, result, CancellationToken.None));
        Assert.AreEqual(0, result.Length);
    }

    [TestMethod]
    public void MissingOrWrongStoreNeverCreatesAnEmptyReplacement()
    {
        using var archive = new MediaArchive();
        string marker = Path.Combine(archive.Root, "media", "media.id");
        File.WriteAllText(marker, "ffffffffffffffffffffffffffffffff");
        Assert.ThrowsExactly<InvalidDataException>(() => { _ = archive.Store.AvailableBytes; });
        File.Delete(marker);
        Assert.ThrowsExactly<FileNotFoundException>(() => { _ = archive.Store.AvailableBytes; });
        Assert.IsFalse(File.Exists(marker));
    }

    [TestMethod]
    public void ManifestRejectsMissingBytesAndUnsafeKeys()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new MediaObjectKey("../staging"));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new MediaManifest(MediaObjectKey.Create(), 4, ImmutableArray<MediaChunk>.Empty));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new MediaManifest(MediaObjectKey.Create(), 4, [MediaChunk.FromBytes(1, "abc"u8)]));
    }

    [TestMethod]
    public async Task ArchivedOriginalRangeRequiresItsWorkspaceAndAccountAndMustBeAvailable()
    {
        using var fixture = new MediaArchive();
        using var metadata = SqliteArchiveMetadata.Open(fixture.Root, fixture.Identity, create: true);
        var bytes = "original"u8.ToArray();
        var chunk = MediaChunk.FromBytes(0, bytes);
        var manifest = new MediaManifest(MediaObjectKey.Create(), bytes.Length, [chunk]);
        fixture.Store.Stage(manifest.Key, chunk, bytes);
        fixture.Store.Publish(manifest);

        using var database = new SqliteConnection($"Data Source={Path.Combine(fixture.Root, "archive.sqlite3")};Pooling=False");
        database.Open();
        using var seed = database.CreateCommand();
        seed.CommandText = """
            INSERT INTO workspaces VALUES (10);
            INSERT INTO accounts (workspace_id, id, name) VALUES (10, 20, 'synthetic');
            INSERT INTO chats (workspace_id, account_id, id, name, selected) VALUES (10, 20, 30, 'synthetic', 1);
            INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused, control_revision)
            VALUES (10, 20, 2, 3, 1, 0, 4);
            INSERT INTO capture_batch (id, workspace_id, account_id, origin, generation, policy_revision, observed_at, delivery)
            VALUES (1, 10, 20, 2, 1, 1, 1, zeroblob(16));
            INSERT INTO capture_input (workspace_id, account_id, batch_id, ordinal, outcome) VALUES (10, 20, 1, 0, 1);
            INSERT INTO captured_observation (id, workspace_id, account_id, chat_id, message_id, batch_id, ordinal,
                                              disposition, deleted, body, source_identity)
            VALUES (1, 10, 20, 30, 40, 1, 0, 1, 0, 'synthetic', X'00');
            INSERT INTO captured_media (id, observation_id, ordinal, kind) VALUES (1, 1, 0, 1);
            INSERT INTO archive_jobs (id, workspace_id, account_id, kind, target, parameters_version, status, current_attempt)
            VALUES (1, 10, 20, 3, 'media:1', 1, 2, 1);
            INSERT INTO work_attempt (id, job_id, process_epoch, generation, policy_revision, episode, expires_at)
            VALUES (1, 1, 'test-epoch', 2, 3, 1, unixepoch() + 300);
            INSERT INTO retained_original (media_id, job_id, object_key, phase, received, checked, manifest)
            VALUES (1, 1, $key, 3, $length, $length, $manifest);
            INSERT INTO retained_chunk (media_id, offset, len, digest) VALUES (1, 0, $length, $chunk);
            """;
        seed.Parameters.AddWithValue("$key", manifest.Key.Value);
        seed.Parameters.AddWithValue("$length", bytes.Length);
        seed.Parameters.AddWithValue("$manifest", manifest.Digest.ToArray());
        seed.Parameters.AddWithValue("$chunk", chunk.Sha256.ToArray());
        seed.ExecuteNonQuery();

        var originals = new ArchiveOriginals(metadata, fixture.Store);
        var scope = new AccountArchive(10, 20);
        var revision = new MediaRevisionId(1);
        using var output = new MemoryStream();
        Assert.IsFalse(await originals.CopyRangeAsync(scope, revision, 2, 3, output, CancellationToken.None));
        var claim = new MediaPublication(scope, revision, JobId: 1, AttemptId: 1, ProcessEpoch: "test-epoch",
            Generation: 2, PolicyRevision: 3, ControlRevision: 4);
        Assert.IsFalse(originals.Publish(claim with { ControlRevision = 3 }, manifest));
        Assert.IsFalse(await originals.CopyRangeAsync(scope, revision, 2, 3, output, CancellationToken.None));

        Assert.IsTrue(originals.Publish(claim, manifest));
        Assert.IsTrue(originals.Publish(claim, manifest));
        seed.CommandText = "SELECT count(*) FROM browser_notifications";
        Assert.AreEqual(1L, seed.ExecuteScalar());
        seed.CommandText = "SELECT status FROM archive_jobs WHERE id = 1";
        Assert.AreEqual(7L, seed.ExecuteScalar());
        seed.CommandText = "SELECT result FROM work_attempt WHERE id = 1";
        Assert.AreEqual(1L, seed.ExecuteScalar());

        Assert.IsFalse(await originals.CopyRangeAsync(new AccountArchive(11, 20), revision, 2, 3, output, CancellationToken.None));
        Assert.IsFalse(await originals.CopyRangeAsync(new AccountArchive(10, 21), revision, 2, 3, output, CancellationToken.None));
        Assert.AreEqual(0, output.Length);
        Assert.IsTrue(await originals.CopyRangeAsync(scope, revision, 2, 3, output, CancellationToken.None));
        CollectionAssert.AreEqual("igi"u8.ToArray(), output.ToArray());
    }

    private sealed class MediaArchive : IDisposable
    {
        private readonly DirectoryInfo _directory;

        internal MediaArchive()
        {
            if (!OperatingSystem.IsWindows())
                Assert.Inconclusive("The local media adapter is exercised on Windows.");

            _directory = Directory.CreateTempSubdirectory("TeleVault-media-");
            File.WriteAllText(Path.Combine(Root, "store.id"), Identity.Value);
            Store = LocalMediaStore.Open(Root, Identity, create: true, new WindowsArchiveFiles());
        }

        internal ArchiveIdentity Identity { get; } = new("0123456789abcdef0123456789abcdef");
        internal string Root => _directory.FullName;
        internal IBinaryStore Store { get; }
        internal string StagePath(MediaObjectKey key) => Path.Combine(Root, "media", "staging", key.Value);
        internal string OriginalPath(MediaObjectKey key) => Path.Combine(Root, "media", "originals", key.Value);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
