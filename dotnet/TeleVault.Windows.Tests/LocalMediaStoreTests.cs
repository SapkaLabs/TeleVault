using TeleVault.Application;
using TeleVault.Contracts;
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
    public void ArchivedOriginalRangeRequiresItsWorkspaceAndAccountAndMustBeAvailable()
    {
        using var fixture = new MediaArchive();
        using var metadata = SqliteArchiveDatabase.Open(Path.Combine(fixture.Root, "database"), fixture.Identity, create: true);
        var bytes = "original"u8.ToArray();
        var chunk = MediaChunk.FromBytes(0, bytes);
        var manifest = new MediaManifest(MediaObjectKey.Create(), bytes.Length, [chunk]);
        fixture.Store.Stage(manifest.Key, chunk, bytes);
        fixture.Store.Publish(manifest);

        using var database = new SqliteConnection($"Data Source={Path.Combine(fixture.Root, "database", "archive.sqlite3")};Pooling=False");
        database.Open();
        using var seed = database.CreateCommand();
        seed.CommandText = """
            INSERT INTO Workspace (Id) VALUES (10);
                INSERT INTO BrowserStream (WorkspaceId, Epoch, HighWater, Floor)
                VALUES (10, '01112233-4455-6677-8899-AABBCCDDEEFF', 0, 0);
            INSERT INTO TelegramAccount (WorkspaceId, AccountId, Name, SortName) VALUES (10, 20, 'Synthetic', 'synthetic');
            INSERT INTO Peer (WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
            VALUES (10, 20, 30, 30, 3, 123, 'Synthetic chat', 'synthetic chat', 1);
            INSERT INTO AccountControl (WorkspaceId, AccountId, Generation, PolicyRevision, SourceEnabled, Paused, Revision)
            VALUES (10, 20, 2, 3, 1, 0, 4);
            INSERT INTO CaptureBatch (Id, WorkspaceId, AccountId, Origin, Generation, PolicyRevision, ControlRevision, ObservedAt, Delivery)
            VALUES (1, 10, 20, 2, 1, 1, 1, 1, '00000000-0000-0000-0000-000000000000');
            INSERT INTO CaptureInputRow (WorkspaceId, AccountId, BatchId, Ordinal, Outcome) VALUES (10, 20, 1, 0, 1);
            INSERT INTO Message (WorkspaceId, AccountId, Id, PeerId, SourceId) VALUES (10, 20, 1, 30, 40);
            INSERT INTO MessageObservationRow (Id, WorkspaceId, AccountId, MessageId, BatchId, Ordinal,
                                               Disposition, Deleted, Body, SourceIdentity)
            VALUES (1, 10, 20, 1, 1, 0, 1, 0, 'synthetic', X'00');
            INSERT INTO MediaRevision (Id, WorkspaceId, AccountId, ObservationId, Position, Kind) VALUES (1, 10, 20, 1, 0, 1);
            INSERT INTO ArchiveJob (Id, WorkspaceId, AccountId, Kind, Target, PeerId, MediaId, Status, AttemptId,
                                    Progress, Failures, Episode, EligibleAt)
            VALUES (1, 10, 20, 3, 'media:1', 30, 1, 2, 1, 0, 0, 1, 0);
            INSERT INTO JobAttempt (Id, WorkspaceId, AccountId, JobId, Owner, Generation, PolicyRevision,
                                    ControlRevision, Episode, ExpiresAt)
            VALUES (1, 10, 20, 1, '00112233-4455-6677-8899-AABBCCDDEEFF', 2, 3, 4, 1, unixepoch() + 300);
            INSERT INTO Blob (WorkspaceId, AccountId, Id, StorageKey) VALUES (10, 20, 1, $key);
            INSERT INTO MediaAcquisition (WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase, Received, Checked, Digest, Reserved, Damaged)
            VALUES (10, 20, 1, 1, 1, 3, $length, $length, $manifest, 0, 0);
            INSERT INTO VerifiedChunk (WorkspaceId, AccountId, BlobId, Offset, Length, Digest) VALUES (10, 20, 1, 0, $length, $chunk);
            """;
        seed.Parameters.AddWithValue("$key", manifest.Key.Value);
        seed.Parameters.AddWithValue("$length", bytes.Length);
        seed.Parameters.AddWithValue("$manifest", manifest.Digest.ToArray());
        seed.Parameters.AddWithValue("$chunk", chunk.Sha256.ToArray());
        seed.ExecuteNonQuery();

        var publication = new SharedOriginals(metadata, fixture.Store);
        var originals = new OriginalOperations(metadata, fixture.Store);
        var scope = new AccountArchive(10, 20);
        var revision = new MediaRevisionId(1);
        var grant = PrincipalFixture.Local(10);
        Assert.IsNull(originals.Locate(grant, scope, revision));
        var claim = new MediaPublication(scope, revision, JobId: 1, AttemptId: 1, ProcessEpoch: "00112233445566778899aabbccddeeff",
            Generation: 2, PolicyRevision: 3, ControlRevision: 4);
        var runtime = AccessAdmission.ResolveRuntime(new LiveCaptureAuthority(scope, 2, 3, 4));
        var staleRuntime = AccessAdmission.ResolveRuntime(new LiveCaptureAuthority(scope, 2, 3, 3));
        Assert.IsFalse(publication.Publish(staleRuntime, claim with { ControlRevision = 3 }, manifest));
        Assert.IsNull(originals.Locate(grant, scope, revision));

        Assert.IsTrue(publication.Publish(runtime, claim, manifest));
        seed.CommandText = "SELECT Resource FROM BrowserNotification ORDER BY Resource";
        AssertPublicationNotifications();
        Assert.IsTrue(publication.Publish(runtime, claim, manifest));
        AssertPublicationNotifications();
        seed.CommandText = "SELECT status FROM ArchiveJob WHERE id = 1";
        Assert.AreEqual(7L, seed.ExecuteScalar());
        seed.CommandText = "SELECT result FROM JobAttempt WHERE id = 1";
        Assert.AreEqual(1L, seed.ExecuteScalar());

        Assert.ThrowsExactly<KeyNotFoundException>(() => originals.Locate(grant, new AccountArchive(11, 20), revision));
        Assert.IsNull(originals.Locate(grant, new AccountArchive(10, 21), revision));
        var reference = originals.Locate(grant, scope, revision);
        Assert.IsNotNull(reference);
        using var file = originals.Open(grant, reference);
        var buffer = new byte[bytes.Length];
        var block = file.ReadBlock(grant, 2, buffer);
        CollectionAssert.AreEqual("igi"u8.ToArray(), buffer.AsSpan((int)(2 - block.Offset), 3).ToArray());

        void AssertPublicationNotifications()
        {
            using var rows = seed.ExecuteReader();
            List<ArchiveResource> resources = [];
            while (rows.Read())
                resources.Add((ArchiveResource)rows.GetInt32(0));
            CollectionAssert.AreEqual(new[] { ArchiveResource.Archive, ArchiveResource.Work }, resources);
        }
    }

    private sealed class MediaArchive : IDisposable
    {
        private readonly DirectoryInfo _directory;

        internal MediaArchive()
        {
            if (!OperatingSystem.IsWindows())
                Assert.Inconclusive("The local media adapter is exercised on Windows.");

            _directory = Directory.CreateTempSubdirectory("TeleVault-media-");
            Directory.CreateDirectory(Path.Combine(Root, "database"));
            File.WriteAllText(Path.Combine(Root, "database", "store.id"), Identity.Value);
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
