using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public async Task ConsolidationVerifiesLegacyCandidatesAndPreservesReadersAcrossInterruptedCleanup()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var owner = PrincipalFixture.Local(scope.WorkspaceId);
        var store = fixture.CreateBinaryStore();
        var processing = new MediaProcessingService(archive, store, TimeProvider.System);
        using var exports = new PreparedChatExports(fixture.ExportWriter(originals: store), fixture.Root);
        var operation = new OriginalConsolidation(archive, store, processing, exports);
        var originalReader = fixture.MapOriginals(store);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        byte[] thumbnail = AttachmentThumbnailTests.SampleJpeg();
        byte[] content = Enumerable.Repeat((byte)65, 4096).ToArray();
        var foreign = fixture.Seed(WorkspaceA, 106, "Other account");
        fixture.CommitFixtures([Media(18), Media(19), Media(20), Media(21), Media(22)], fixture.First);
        fixture.CommitFixtures([Media(18)], foreign.Item1);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(fixture.Root, "archive.sqlite3"), Pooling = false, ForeignKeys = true,
        }.ToString());
        connection.Open();
        var good = SeedLegacy(fixture.First, fixture.FirstChat, 18);
        var duplicate = SeedLegacy(fixture.First, fixture.FirstChat, 19, split: true);
        var missing = SeedLegacy(fixture.First, fixture.FirstChat, 20);
        var corrupt = SeedLegacy(fixture.First, fixture.FirstChat, 21);
        var busy = SeedLegacy(fixture.First, fixture.FirstChat, 22);
        var other = SeedLegacy(foreign.Item1, foreign.Item2, 18);
        Assert.AreEqual(MediaProcessingState.Complete,
            await processing.CompressAsync(owner, fixture.First, duplicate.Revision, Guid.NewGuid(), CancellationToken.None));
        File.Delete(PathFor(missing.Manifest));
        File.WriteAllBytes(PathFor(corrupt.Manifest), new byte[content.Length]);
        Execute("UPDATE ArchiveJob SET Status = 2 WHERE MediaId = " + busy.Revision.Value);

        Assert.ThrowsExactly<KeyNotFoundException>(() => operation.Run(PrincipalFixture.Local(WorkspaceB), scope, false, CancellationToken.None));
        var dryRun = operation.Run(owner, scope, false, CancellationToken.None);
        Assert.AreEqual(1L, dryRun.CandidateGroups);
        Assert.AreEqual(3L, dryRun.DuplicatePaths);
        Assert.AreEqual(3L * content.Length, dryRun.CandidateBytes);
        Assert.AreEqual(2L, dryRun.VerifiedObjects);
        Assert.AreEqual(2L, dryRun.UnverifiedOrDamagedObjects);
        Assert.AreEqual(1L, dryRun.ActiveExclusions);
        Assert.AreEqual(0L, dryRun.ReclaimedBytes);
        Assert.AreEqual(duplicate.Manifest.Key, archive.FindAvailableOriginal(scope, duplicate.Revision)!.Key);

        Execute("""
            CREATE TRIGGER synthetic_before_repoint BEFORE UPDATE OF BlobId ON MediaAcquisition
            WHEN OLD.BlobId <> NEW.BlobId BEGIN SELECT RAISE(ABORT, 'synthetic before reassignment'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => operation.Run(owner, scope, true, CancellationToken.None));
        Assert.AreEqual(duplicate.Manifest.Key, archive.FindAvailableOriginal(scope, duplicate.Revision)!.Key);
        Assert.IsTrue(File.Exists(PathFor(duplicate.Manifest)));
        Execute("DROP TRIGGER synthetic_before_repoint");

        var reference = originalReader.Locate(owner, scope, duplicate.Revision, new(fixture.FirstChat, 19))!;
        using (var opened = originalReader.Open(owner, reference))
        {
            var report = operation.Run(owner, scope, true, CancellationToken.None);
            Assert.AreEqual(1L, report.RepointedAttachments);
            Assert.AreEqual(0L, report.ReclaimedBytes);
            Assert.AreEqual(1L, report.DeferredCleanup);
            Assert.AreEqual(good.Manifest.Key, archive.FindAvailableOriginal(scope, duplicate.Revision)!.Key);
            Assert.IsTrue(File.Exists(PathFor(duplicate.Manifest)));
            var buffer = new byte[content.Length];
            Assert.AreEqual(content.Length, opened.ReadBlock(owner, 0, buffer).Length);
            CollectionAssert.AreEqual(content, buffer);
        }

        Execute("""
            CREATE TRIGGER synthetic_after_unlink BEFORE DELETE ON Blob
            WHEN OLD.Retired = 1 BEGIN SELECT RAISE(ABORT, 'synthetic after unlink'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => operation.Run(owner, scope, true, CancellationToken.None));
        Assert.IsFalse(File.Exists(PathFor(duplicate.Manifest)));
        Execute("DROP TRIGGER synthetic_after_unlink");

        var retry = operation.Run(owner, scope, true, CancellationToken.None);
        Assert.AreEqual(0L, retry.RepointedAttachments);
        Assert.AreEqual(0L, retry.ReclaimedBytes);
        Assert.IsEmpty(archive.ReadRetiredOriginals(scope, 0, 32));
        var repeat = operation.Run(owner, scope, true, CancellationToken.None);
        Assert.AreEqual(retry, repeat);
        Assert.IsTrue(File.Exists(PathFor(good.Manifest)));
        Assert.IsTrue(File.Exists(PathFor(busy.Manifest)));
        Assert.IsTrue(File.Exists(PathFor(other.Manifest)));
        Assert.AreEqual(other.Manifest.Key, archive.FindAvailableOriginal(foreign.Item1.Scope, other.Revision)!.Key);
        Assert.IsNotEmpty(archive.ReadCompressedCopy(scope, new(fixture.FirstChat, 19), duplicate.Revision, 1, CancellationToken.None));
        CollectionAssert.AreEqual(thumbnail, archive.ReadReaderThumbnail(scope, duplicate.Revision, 1));

        // A new acquisition and the inventory can race while both target the same verified file.
        fixture.CommitFixtures([Media(23), Media(24)], previousReceipt: 2);
        var lateDuplicate = SeedLegacy(fixture.First, fixture.FirstChat, 23, split: true);
        var downloader = new ArchiveMediaDownloader(archive, store);
        var runtime = AccessAdmission.ResolveRuntime(fixture.First);
        using var ready = new Barrier(2);
        var consolidation = Task.Run(() =>
        {
            Assert.IsTrue(ready.SignalAndWait(TimeSpan.FromSeconds(10)));
            return operation.Run(owner, scope, true, CancellationToken.None);
        });
        var acquisition = Task.Run(async () =>
        {
            Assert.IsTrue(ready.SignalAndWait(TimeSpan.FromSeconds(10)));
            for (int attempt = 0; attempt < 16; attempt++)
                if (!await downloader.DownloadAsync(runtime, fixture.First, new SharingOriginalSource(content, content)))
                    return;
            Assert.Fail("The synthetic acquisition did not drain.");
        });
        await Task.WhenAll(consolidation, acquisition);
        Assert.IsGreaterThanOrEqualTo(content.Length, (await consolidation).ReclaimedBytes);
        Assert.IsFalse(File.Exists(PathFor(lateDuplicate.Manifest)));
        Assert.AreEqual(good.Manifest.Key, archive.FindAvailableOriginal(scope, Revision(fixture.First, fixture.FirstChat, 24))!.Key);

        MessageObservation Media(int id) => new(peer, id, new(0, id), [(byte)id],
            new PresentMessage("Synthetic file", [new(CapturedMediaKind.Document, id, "application/octet-stream",
                "synthetic.bin", content.Length, ProtectedLocator: [7], Thumbnail: RetainedAttachmentThumbnail.Read(thumbnail))]));

        MediaRevisionId Revision(LiveCaptureAuthority authority, long chat, int id) =>
            new(archive.ReadReaderTimeline(authority.Scope, chat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == id).Media.Single().Id);

        (MediaRevisionId Revision, MediaManifest Manifest) SeedLegacy(LiveCaptureAuthority authority, long chat, int id, bool split = false)
        {
            var revision = Revision(authority, chat, id);
            var key = MediaObjectKey.Create();
            var manifest = new MediaManifest(key, content.Length, split
                ? [MediaChunk.FromBytes(0, content.AsSpan(0, 1024)), MediaChunk.FromBytes(1024, content.AsSpan(1024))]
                : [MediaChunk.FromBytes(0, content)]);
            foreach (var chunk in manifest.Chunks)
                store.Stage(key, chunk, content.AsSpan((int)chunk.Offset, chunk.Length));
            store.Publish(manifest);
            using var transaction = connection.BeginTransaction();
            using var allocate = connection.CreateCommand();
            allocate.Transaction = transaction;
            allocate.CommandText = "UPDATE ArchiveStore SET LastId = LastId + 1 RETURNING LastId";
            var blob = (long)allocate.ExecuteScalar()!;
            using var seed = connection.CreateCommand();
            seed.Transaction = transaction;
            seed.CommandText = """
                INSERT INTO Blob (WorkspaceId, AccountId, Id, StorageKey) VALUES ($workspace, $account, $blob, $key);
                INSERT INTO MediaAcquisition (WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase, Received, Checked, Digest, Reserved, Damaged)
                SELECT $workspace, $account, $media, Id, $blob, 5, $length, $length, $manifestDigest, 0, 0 FROM ArchiveJob
                WHERE WorkspaceId = $workspace AND AccountId = $account AND MediaId = $media;
                UPDATE ArchiveJob SET Status = 7, Progress = $length
                WHERE WorkspaceId = $workspace AND AccountId = $account AND MediaId = $media;
                """;
            seed.Parameters.AddWithValue("$workspace", authority.Scope.WorkspaceId);
            seed.Parameters.AddWithValue("$account", authority.Scope.AccountId);
            seed.Parameters.AddWithValue("$blob", blob);
            seed.Parameters.AddWithValue("$key", key.Value);
            seed.Parameters.AddWithValue("$media", revision.Value);
            seed.Parameters.AddWithValue("$length", content.Length);
            seed.Parameters.AddWithValue("$manifestDigest", manifest.Digest.ToArray());
            Assert.AreEqual(3, seed.ExecuteNonQuery());
            seed.CommandText = """
                INSERT INTO VerifiedChunk (WorkspaceId, AccountId, BlobId, Offset, Length, Digest)
                VALUES ($workspace, $account, $blob, $offset, $chunkLength, $chunkDigest)
                """;
            var offset = seed.Parameters.AddWithValue("$offset", 0L);
            var length = seed.Parameters.AddWithValue("$chunkLength", 0);
            var digest = seed.Parameters.AddWithValue("$chunkDigest", Array.Empty<byte>());
            foreach (var chunk in manifest.Chunks)
            {
                offset.Value = chunk.Offset;
                length.Value = chunk.Length;
                digest.Value = chunk.Sha256.ToArray();
                Assert.AreEqual(1, seed.ExecuteNonQuery());
            }
            transaction.Commit();
            return (revision, manifest);
        }

        string PathFor(MediaManifest manifest) => Path.Combine(fixture.Root, "media", "originals", manifest.Key.Value);

        void Execute(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
