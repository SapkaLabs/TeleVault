using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
        var files = new FixtureArchiveFiles();
        var store = fixture.CreateBinaryStore(files);
        var processing = new MediaProcessingService(archive, store, TimeProvider.System);
        using var exports = new PreparedChatExports(fixture.ExportWriter(originals: store), fixture.Root);
        var operation = new OriginalConsolidation(archive, store, processing, exports);
        var originalReader = fixture.MapOriginals(store);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        byte[] thumbnail = AttachmentThumbnailTests.SampleJpeg();
        byte[] content = Enumerable.Repeat((byte)65, 4096).ToArray();
        var foreign = fixture.Seed(WorkspaceA, 106, "Other account");
        fixture.CommitFixtures([Media(18), Media(19), Media(20), Media(21), Media(22), Media(30), Media(31)], fixture.First);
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
        var distinct = SeedLegacy(fixture.First, fixture.FirstChat, 31, different: true);
        var other = SeedLegacy(foreign.Item1, foreign.Item2, 18);
        var secondReference = Revision(fixture.First, fixture.FirstChat, 30);
        Execute($"""
            INSERT INTO MediaAcquisition (WorkspaceId, AccountId, MediaId, JobId, BlobId, Phase, Received, Checked, Digest, Reserved, Damaged)
            SELECT existing.WorkspaceId, existing.AccountId, work.MediaId, work.Id, existing.BlobId, existing.Phase,
                existing.Received, existing.Checked, existing.Digest, 0, 0
            FROM MediaAcquisition existing JOIN ArchiveJob work
                ON (work.WorkspaceId, work.AccountId) = (existing.WorkspaceId, existing.AccountId)
            WHERE existing.MediaId = {duplicate.Revision.Value} AND work.MediaId = {secondReference.Value};
            UPDATE ArchiveJob SET Status = 7, Progress = {content.Length} WHERE MediaId = {secondReference.Value};
            """);
        Assert.AreEqual(MediaProcessingState.Complete,
            await processing.CompressAsync(owner, fixture.First, duplicate.Revision, Guid.NewGuid(), CancellationToken.None));
        File.Delete(PathFor(missing.Manifest));
        File.WriteAllBytes(PathFor(corrupt.Manifest), new byte[content.Length]);
        Execute("UPDATE ArchiveJob SET Status = 2 WHERE MediaId = " + busy.Revision.Value);

        Assert.ThrowsExactly<KeyNotFoundException>(() => operation.Run(PrincipalFixture.Local(WorkspaceB), scope, false, CancellationToken.None));
        var dryRun = operation.Run(owner, scope, false, CancellationToken.None);
        Assert.AreEqual(1L, dryRun.CandidateGroups);
        Assert.AreEqual(4L, dryRun.DuplicatePaths);
        Assert.AreEqual(4L * content.Length, dryRun.CandidateBytes);
        Assert.AreEqual(3L, dryRun.VerifiedObjects);
        Assert.AreEqual(1L, dryRun.VerifiedDuplicatePaths);
        Assert.AreEqual((long)content.Length, dryRun.VerifiedDuplicateBytes);
        Assert.AreEqual(2L, dryRun.UnverifiedOrDamagedObjects);
        Assert.AreEqual(1L, dryRun.ActiveExclusions);
        Assert.AreEqual(0L, dryRun.ReclaimedBytes);
        Assert.AreEqual(duplicate.Manifest.Key, archive.FindAvailableOriginal(scope, duplicate.Revision)!.Key);
        Assert.AreEqual(0L, Audited("original-consolidation-completed"));

        Execute("""
            CREATE TRIGGER synthetic_before_repoint BEFORE UPDATE OF BlobId ON MediaAcquisition
            WHEN OLD.BlobId <> NEW.BlobId BEGIN SELECT RAISE(ABORT, 'synthetic before reassignment'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => operation.Run(owner, scope, true, CancellationToken.None));
        Assert.AreEqual(duplicate.Manifest.Key, archive.FindAvailableOriginal(scope, duplicate.Revision)!.Key);
        Assert.IsTrue(File.Exists(PathFor(duplicate.Manifest)));
        Assert.AreEqual(1L, Audited("original-consolidation-interrupted"));
        Execute("DROP TRIGGER synthetic_before_repoint");

        var reference = originalReader.Locate(owner, scope, duplicate.Revision, new(fixture.FirstChat, 19))!;
        using (var opened = originalReader.Open(owner, reference))
        {
            var group = archive.ReadOriginalDuplicateGroups(scope, null, 1).Single();
            var candidate = archive.ReadOriginalDuplicatePaths(scope, group, 0, 32)
                .Select(id => archive.ReadConsolidationCandidate(scope, id, group))
                .Single(row => row?.Manifest?.Key == duplicate.Manifest.Key)!;
            using (var verified = SharedOriginals.Verify(store, candidate.Manifest!, CancellationToken.None))
            {
                var canonical = archive.FindCanonicalOriginal(scope, verified.Content)!.Manifest!;
                using var survivor = SharedOriginals.Verify(store, canonical, CancellationToken.None);
                Assert.AreEqual(new OriginalConsolidationCommit(OriginalConsolidationState.Repointed, 1),
                    archive.ConsolidateVerifiedOriginal(scope, candidate.Blob, new(candidate.Manifest!, verified.Content, canonical), 1));
            }
            Assert.IsEmpty(archive.ReadRetiredOriginals(scope, 0, 32));
            var buffer = new byte[content.Length];
            Assert.AreEqual(1024, opened.ReadBlock(owner, 0, buffer).Length);
            Assert.AreEqual(content.Length - 1024, opened.ReadBlock(owner, 1024, buffer.AsSpan(1024)).Length);
            CollectionAssert.AreEqual(content, buffer);

            var report = operation.Run(owner, scope, true, CancellationToken.None);
            Assert.AreEqual(1L, report.RepointedAttachments);
            Assert.AreEqual(0L, report.ReclaimedBytes);
            Assert.AreEqual(1L, report.DeferredCleanup);
            Assert.AreEqual(1L, Audited("original-consolidation-cleanup-deferred"));
            Assert.AreEqual(good.Manifest.Key, archive.FindAvailableOriginal(scope, duplicate.Revision)!.Key);
            Assert.IsTrue(File.Exists(PathFor(duplicate.Manifest)));
            Array.Clear(buffer);
            Assert.AreEqual(1024, opened.ReadBlock(owner, 0, buffer).Length);
            Assert.AreEqual(content.Length - 1024, opened.ReadBlock(owner, 1024, buffer.AsSpan(1024)).Length);
            CollectionAssert.AreEqual(content, buffer);
        }

        Execute("""
            CREATE TRIGGER synthetic_after_unlink BEFORE DELETE ON Blob
            WHEN OLD.Retired = 1 BEGIN SELECT RAISE(ABORT, 'synthetic after unlink'); END;
            """);
        Assert.ThrowsExactly<SqliteException>(() => operation.Run(owner, scope, true, CancellationToken.None));
        Assert.IsFalse(File.Exists(PathFor(duplicate.Manifest)));
        Execute("DROP TRIGGER synthetic_after_unlink");
        using (var moved = originalReader.Open(owner, reference))
        {
            var buffer = new byte[content.Length];
            Assert.AreEqual(content.Length, moved.ReadBlock(owner, 0, buffer).Length);
            CollectionAssert.AreEqual(content, buffer);
        }

        var retry = operation.Run(owner, scope, true, CancellationToken.None);
        Assert.AreEqual(0L, retry.RepointedAttachments);
        Assert.AreEqual(0L, retry.ReclaimedBytes);
        Assert.IsEmpty(archive.ReadRetiredOriginals(scope, 0, 32));
        var repeat = operation.Run(owner, scope, true, CancellationToken.None);
        Assert.AreEqual(retry, repeat);
        Assert.IsTrue(File.Exists(PathFor(good.Manifest)));
        Assert.IsTrue(File.Exists(PathFor(busy.Manifest)));
        Assert.IsTrue(File.Exists(PathFor(other.Manifest)));
        Assert.AreEqual(distinct.Manifest.Key, archive.FindAvailableOriginal(scope, distinct.Revision)!.Key);
        Assert.AreEqual(other.Manifest.Key, archive.FindAvailableOriginal(foreign.Item1.Scope, other.Revision)!.Key);
        Assert.IsNotEmpty(archive.ReadCompressedCopy(scope, new(fixture.FirstChat, 19), duplicate.Revision, 1, CancellationToken.None));
        CollectionAssert.AreEqual(thumbnail, archive.ReadReaderThumbnail(scope, duplicate.Revision, 1));

        // A new acquisition and the inventory can race while both target the same verified file.
        fixture.CommitFixtures([Media(23), Media(24)], previousReceipt: 2);
        var lateDuplicate = SeedLegacy(fixture.First, fixture.FirstChat, 23, split: true);
        var downloader = new ArchiveMediaDownloader(archive, store);
        var runtime = AccessAdmission.ResolveRuntime(fixture.First);
        var verifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueVerification = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        files.OpeningFile = path =>
        {
            if (path == PathFor(lateDuplicate.Manifest) && verifying.TrySetResult())
                continueVerification.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        };
        var consolidation = Task.Run(() => operation.Run(owner, scope, true, CancellationToken.None));
        try
        {
            await verifying.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.ThrowsExactly<OriginalConsolidationBusyException>(() => operation.Run(owner, scope, false, CancellationToken.None));
            for (int attempt = 0; attempt < 16; attempt++)
                if (!await downloader.DownloadAsync(runtime, fixture.First, new SharingOriginalSource(content, content)))
                    break;
            Assert.AreEqual(good.Manifest.Key, archive.FindAvailableOriginal(scope, Revision(fixture.First, fixture.FirstChat, 24))!.Key);
        }
        finally
        {
            continueVerification.TrySetResult();
            files.OpeningFile = null;
        }
        Assert.IsGreaterThanOrEqualTo(content.Length, (await consolidation).ReclaimedBytes);
        Assert.IsFalse(File.Exists(PathFor(lateDuplicate.Manifest)));
        Assert.AreEqual(good.Manifest.Key, archive.FindAvailableOriginal(scope, Revision(fixture.First, fixture.FirstChat, 24))!.Key);

        // The previously indexed survivor is missing. A verified replacement must win without deleting either
        // the only healthy matching copy or a distinct object of the same length.
        File.Delete(PathFor(good.Manifest));
        fixture.CommitFixtures([Media(25), Media(26)], previousReceipt: 3);
        var available = SeedLegacy(fixture.First, fixture.FirstChat, 25);
        var redundant = SeedLegacy(fixture.First, fixture.FirstChat, 26, split: true);
        var afterLoss = operation.Run(owner, scope, true, CancellationToken.None);
        Assert.AreEqual(1L, afterLoss.RepointedAttachments);
        Assert.IsTrue(File.Exists(PathFor(available.Manifest)));
        Assert.IsFalse(File.Exists(PathFor(redundant.Manifest)));
        Assert.AreEqual(available.Manifest.Key, archive.FindAvailableOriginal(scope, redundant.Revision)!.Key);
        Assert.AreEqual(distinct.Manifest.Key, archive.FindAvailableOriginal(scope, distinct.Revision)!.Key);

        MessageObservation Media(int id) => new(peer, id, new(0, id), [(byte)id],
            new PresentMessage("Synthetic file", [new(CapturedMediaKind.Document, id, "application/octet-stream",
                "synthetic.bin", content.Length, ProtectedLocator: [7], Thumbnail: RetainedAttachmentThumbnail.Read(thumbnail))]));

        MediaRevisionId Revision(LiveCaptureAuthority authority, long chat, int id) =>
            new(archive.ReadReaderTimeline(authority.Scope, chat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == id).Media.Single().Id);

        (MediaRevisionId Revision, MediaManifest Manifest) SeedLegacy(LiveCaptureAuthority authority, long chat, int id,
            bool split = false, bool different = false)
        {
            var revision = Revision(authority, chat, id);
            var bytes = content;
            if (different)
            {
                bytes = content.ToArray();
                bytes[^1] ^= 0xff;
            }
            return (revision, PublishLegacyOriginal(connection, store, authority.Scope, revision, bytes, split));
        }

        string PathFor(MediaManifest manifest) => Path.Combine(fixture.Root, "media", "originals", manifest.Key.Value);

        void Execute(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        long Audited(string outcome)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT count(*) FROM SecurityAuditEvent started
                JOIN SecurityAuditEvent finished ON (finished.WorkspaceId, finished.AccountId, finished.ActorId, finished.Revision) =
                    (started.WorkspaceId, started.AccountId, started.ActorId, started.Revision)
                WHERE started.WorkspaceId = $workspace AND started.AccountId = $account AND started.ActorId = $owner
                    AND started.Action = 'original-consolidation-started' AND finished.Action = $outcome;
                """;
            command.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
            command.Parameters.AddWithValue("$account", scope.AccountId);
            command.Parameters.AddWithValue("$owner", owner.ApplicationUser);
            command.Parameters.AddWithValue("$outcome", outcome);
            return (long)command.ExecuteScalar()!;
        }
    }

    [TestMethod]
    public void StartupConsolidationUpgradesResumesAndRunsOncePerAccount()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var identity = archive.Identity;
        var scope = fixture.First.Scope;
        var otherScope = fixture.Second.Scope;
        var files = new FixtureArchiveFiles();
        var store = fixture.CreateBinaryStore(files);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        byte[] matching = Enumerable.Repeat((byte)45, 4096).ToArray();
        byte[] unique = Enumerable.Repeat((byte)46, 4096).ToArray();
        fixture.CommitFixtures([Media(81), Media(82), Media(83)], fixture.First);
        fixture.CommitFixtures([Media(81)], fixture.Second);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(fixture.Root, "archive.sqlite3"), Pooling = false, ForeignKeys = true,
        }.ToString());
        connection.Open();

        var first = Revision(scope, fixture.FirstChat, 81);
        var second = Revision(scope, fixture.FirstChat, 82);
        var singleton = Revision(scope, fixture.FirstChat, 83);
        var foreign = Revision(otherScope, fixture.SecondChat, 81);
        var survivor = PublishLegacyOriginal(connection, store, scope, first, matching);
        var redundant = PublishLegacyOriginal(connection, store, scope, second, matching, split: true);
        var distinct = PublishLegacyOriginal(connection, store, scope, singleton, unique);
        var isolated = PublishLegacyOriginal(connection, store, otherScope, foreign, matching);
        Assert.IsFalse(archive.HasPendingOriginalConsolidationUpgrades(CancellationToken.None));

        archive.Dispose();
        using (var predecessor = SqliteArchiveDatabase.Context(connection))
            predecessor.GetService<IMigrator>().Migrate("20261129220200_OriginalConsolidationIndex");

        using (var upgraded = SqliteArchiveDatabase.Open(fixture.Root, identity, create: false))
        {
            var pending = upgraded.ReadOriginalConsolidationUpgrades(null, 1, CancellationToken.None).Single();
            Assert.AreEqual(scope, pending.Scope);
            Assert.AreEqual(otherScope, upgraded.ReadOriginalConsolidationUpgrades(pending.Scope, 1, CancellationToken.None).Single().Scope);
            files.OpeningFile = path =>
            {
                if (path == PathFor(redundant))
                    throw new IOException("Synthetic temporary read failure.");
            };
            Assert.IsFalse(ProcessPending(upgraded));
            var deferred = upgraded.ReadOriginalConsolidationUpgrades(null, 32, CancellationToken.None).Single();
            Assert.AreEqual(scope, deferred.Scope);
            Assert.AreEqual(0L, deferred.Through);
            Assert.AreEqual(redundant.Key, upgraded.FindAvailableOriginal(scope, second)!.Key);
            Assert.AreEqual(isolated.Key, upgraded.FindAvailableOriginal(otherScope, foreign)!.Key);
            using var verified = SharedOriginals.Verify(store, survivor, CancellationToken.None);
            Assert.AreEqual(survivor.Key, upgraded.FindCanonicalOriginal(scope, verified.Content)!.Key);
        }

        int survivorReads = 0;
        files.OpeningFile = path =>
        {
            if (path == PathFor(distinct))
                Assert.Fail("The checkpointed original was verified again.");
            if (path == PathFor(survivor) && ++survivorReads == 1)
            {
                files.PinFailure = new IOException("Synthetic unavailable volume.");
                throw new InvalidDataException("Synthetic volume validation failure.");
            }
        };
        using (var reopened = SqliteArchiveDatabase.Open(fixture.Root, identity, create: false))
        {
            Assert.IsFalse(ProcessPending(reopened));
            Assert.AreEqual(redundant.Key, reopened.FindAvailableOriginal(scope, second)!.Key);
            files.PinFailure = null;
            Assert.IsTrue(ProcessPending(reopened));
            Assert.AreEqual(survivor.Key, reopened.FindAvailableOriginal(scope, first)!.Key);
            Assert.AreEqual(survivor.Key, reopened.FindAvailableOriginal(scope, second)!.Key);
            Assert.AreEqual(isolated.Key, reopened.FindAvailableOriginal(otherScope, foreign)!.Key);
            Assert.IsFalse(File.Exists(PathFor(redundant)));
            files.OpeningFile = null;
            using var verified = SharedOriginals.Verify(store, distinct, CancellationToken.None);
            Assert.AreEqual(distinct.Key, reopened.FindCanonicalOriginal(scope, verified.Content)!.Key);
        }

        files.OpeningFile = _ => Assert.Fail("A completed startup pass opened a file.");
        using (var reopened = SqliteArchiveDatabase.Open(fixture.Root, identity, create: false))
            Assert.IsTrue(ProcessPending(reopened));
        using var audit = connection.CreateCommand();
        audit.CommandText = "SELECT COUNT(*) FROM SecurityAuditEvent WHERE Action = 'startup-original-consolidation-completed' AND ActorId IS NULL";
        Assert.AreEqual(2L, audit.ExecuteScalar());

        bool ProcessPending(IArchiveMetadata metadata)
        {
            var processing = new MediaProcessingService(metadata, store, TimeProvider.System);
            using var exports = new PreparedChatExports(new ChatExportWriter(metadata), fixture.Root);
            using var startup = new StartupOriginalConsolidation(metadata, new(metadata, store, processing, exports));
            return startup.ProcessPending(CancellationToken.None);
        }

        string PathFor(MediaManifest manifest) => Path.Combine(fixture.Root, "media", "originals", manifest.Key.Value);

        MessageObservation Media(int id) => new(peer, id, new(0, id), [(byte)id],
            new PresentMessage("Synthetic file", [new(CapturedMediaKind.Document, id, "application/octet-stream",
                "synthetic.bin", matching.Length, ProtectedLocator: [7])]));

        MediaRevisionId Revision(AccountArchive account, long chat, int id) =>
            new(archive.ReadReaderTimeline(account, chat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == id).Media.Single().Id);
    }

    private static MediaManifest PublishLegacyOriginal(SqliteConnection connection, IBinaryStore store, AccountArchive scope,
        MediaRevisionId revision, byte[] bytes, bool split = false)
    {
        var key = MediaObjectKey.Create();
        var manifest = new MediaManifest(key, bytes.Length, split
            ? [MediaChunk.FromBytes(0, bytes.AsSpan(0, 1024)), MediaChunk.FromBytes(1024, bytes.AsSpan(1024))]
            : [MediaChunk.FromBytes(0, bytes)]);
        foreach (var chunk in manifest.Chunks)
            store.Stage(key, chunk, bytes.AsSpan((int)chunk.Offset, chunk.Length));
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
        seed.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
        seed.Parameters.AddWithValue("$account", scope.AccountId);
        seed.Parameters.AddWithValue("$blob", blob);
        seed.Parameters.AddWithValue("$key", key.Value);
        seed.Parameters.AddWithValue("$media", revision.Value);
        seed.Parameters.AddWithValue("$length", bytes.Length);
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
        return manifest;
    }
}
