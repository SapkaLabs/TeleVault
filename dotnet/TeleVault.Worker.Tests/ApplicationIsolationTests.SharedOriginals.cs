using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public async Task ByteIdenticalOriginalsShareWithinOneAccountAndKeepAttachmentIdentityAndRepair()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var store = fixture.CreateBinaryStore();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var authority = fixture.First;
        var secondPeer = new TelegramPeer(TelegramPeerKind.Group, 8_001);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new(secondPeer, "Synthetic second chat")]));
        var catalog = archive.ReadTelegramCatalog(authority.Scope, 0, string.Empty);
        var secondChat = catalog.Chats.Single(chat => chat.Id != fixture.FirstChat).Id;
        Assert.IsNotNull(archive.TrySetTelegramSelection(authority.Scope, catalog.Revisions.Desired, [new(secondChat, true)]));
        authority = archive.ReadTelegramLivePlan(authority.Scope)!.Authority;
        Assert.IsTrue(archive.TryApplyTelegramPolicy(authority));

        byte[] bytes = Enumerable.Repeat((byte)0x41, 4096).ToArray();
        byte[] different = bytes.ToArray();
        different[^1] = 0x42;
        var first = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures([
            Attachment(first, 18, 3, 81, "A1.bin"),
            Attachment(secondPeer, 18, 4, 82, "B1.bin"),
            Attachment(first, 19, 5, 83, "A1.bin"),
        ], authority);
        var (separateAccount, separateChat) = fixture.Seed(WorkspaceA, 105, "other Telegram account");
        fixture.CommitFixtures([Attachment(first, 18, 3, 81, "A1.bin")], separateAccount);
        fixture.CommitFixtures([Attachment(first, 18, 3, 81, "A1.bin")], fixture.Second);

        var downloader = new ArchiveMediaDownloader(archive, store);
        var source = new SharingOriginalSource(bytes, different);
        await Drain(authority);
        await Drain(separateAccount);
        await Drain(fixture.Second);

        var originals = fixture.MapOriginals(store);
        var firstAnchor = new ReaderAnchor(fixture.FirstChat, 18);
        var secondAnchor = new ReaderAnchor(secondChat, 18);
        var firstRevision = Revision(authority.Scope, firstAnchor);
        var secondRevision = Revision(authority.Scope, secondAnchor);
        var a = originals.Locate(owner, authority.Scope, firstRevision, firstAnchor)!;
        var b = originals.Locate(owner, authority.Scope, secondRevision, secondAnchor)!;
        Assert.IsNotNull(a);
        Assert.IsNotNull(b);
        Assert.AreNotEqual(firstRevision, secondRevision);
        Assert.AreEqual("A1.bin", a.Original.FileName);
        Assert.AreEqual("B1.bin", b.Original.FileName);
        Assert.AreEqual(a.Original.Key, b.Original.Key);
        Assert.IsNull(originals.Locate(owner, authority.Scope, secondRevision, firstAnchor));
        Assert.IsNull(originals.Locate(owner, separateAccount.Scope, firstRevision));
        Assert.AreEqual(3L * bytes.Length, archive.ReadVerifiedMediaBytes(WorkspaceA));

        foreach (var (scope, anchor) in new[] {
            (authority.Scope, new ReaderAnchor(fixture.FirstChat, 19)),
            (separateAccount.Scope, new ReaderAnchor(separateChat, 18)),
            (fixture.Second.Scope, new ReaderAnchor(fixture.SecondChat, 18)),
        })
        {
            var principal = PrincipalFixture.Local(scope.WorkspaceId);
            var separate = originals.Locate(principal, scope, Revision(scope, anchor), anchor);
            Assert.IsNotNull(separate);
            Assert.AreNotEqual(a.Original.Key, separate.Original.Key);
        }

        var firstManifest = archive.FindAvailableOriginal(authority.Scope, firstRevision)!;
        var processing = new MediaProcessingService(archive, store, TimeProvider.System);
        Assert.AreEqual(MediaProcessingState.Complete,
            await processing.CompressAsync(owner, authority, firstRevision, Guid.NewGuid(), CancellationToken.None));
        Assert.IsNotEmpty(archive.ReadCompressedCopy(authority.Scope, firstAnchor, firstRevision, 1, CancellationToken.None));
        Assert.ThrowsExactly<KeyNotFoundException>(() =>
            archive.ReadCompressedCopy(authority.Scope, secondAnchor, secondRevision, 1, CancellationToken.None));

        using (var opened = originals.Open(owner, b))
        {
            var buffer = new byte[MediaChunk.MaximumLength];
            var chunk = opened.ReadBlock(owner, 0, buffer);
            CollectionAssert.AreEqual(bytes, buffer[..chunk.Length]);
        }
        string path = Path.Combine(fixture.Root, "media", "originals", a.Original.Key.Value);
        string backup = path + ".synthetic-backup";
        File.Move(path, backup);
        var repair = fixture.RepairOperations(store);
        Assert.AreEqual(OriginalCheckState.MissingObject,
            (await repair.CheckAsync(owner, authority.Scope, firstAnchor, firstRevision, CancellationToken.None)).State);
        Assert.IsNull(originals.Locate(owner, authority.Scope, secondRevision, secondAnchor));
        File.Move(backup, path);
        Assert.AreEqual(OriginalCheckState.Verified,
            (await repair.CheckAsync(owner, authority.Scope, secondAnchor, secondRevision, CancellationToken.None)).State);
        Assert.AreEqual(firstManifest.Key, archive.FindAvailableOriginal(authority.Scope, firstRevision)!.Key);
        Assert.IsNotEmpty(archive.ReadCompressedCopy(authority.Scope, firstAnchor, firstRevision, 1, CancellationToken.None));

        MediaRevisionId Revision(AccountArchive scope, ReaderAnchor anchor) => new(archive.ReadReaderTimeline(scope, anchor.Chat,
            new(ReaderTimelinePage.Latest)).Rows.Single(row => row.Anchor == anchor).Media.Single().Id);

        MessageObservation Attachment(TelegramPeer peer, int message, int transition, long file, string name) =>
            new(peer, message, new(0, transition), [(byte)transition],
                new PresentMessage("Synthetic video", [new(CapturedMediaKind.Document, file, "video/mp4", name,
                    bytes.Length, ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.Video)]));

        async Task Drain(LiveCaptureAuthority selected)
        {
            var runtime = AccessAdmission.ResolveRuntime(selected);
            for (int attempt = 0; attempt < 30; attempt++)
                if (!await downloader.DownloadAsync(runtime, selected, source))
                    return;
            Assert.Fail("The synthetic transfer queue did not drain.");
        }
    }

    [TestMethod]
    public async Task ConcurrentOriginalPublicationKeepsExactReceiptsAndWaitsForOpenReadersBeforeReclaim()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var store = fixture.CreateBinaryStore();
        var authority = fixture.First;
        var scope = authority.Scope;
        var principal = AccessAdmission.ResolveRuntime(authority);
        var source = new TelegramPeer(TelegramPeerKind.Group, 99);
        byte[] bytes = "the same captured original"u8.ToArray();
        fixture.CommitFixtures([
            Attachment(18, 81),
            Attachment(19, 82),
        ]);

        var receiving = ClaimTwo(MediaRecoveryPhase.Receiving);
        foreach (var claim in receiving)
        {
            var chunk = MediaChunk.FromBytes(0, bytes);
            store.Stage(claim.Prefix.Key, chunk, bytes);
            Assert.IsTrue(archive.TryCommitMediaChunk(claim, chunk, true, [7]));
        }
        foreach (var claim in ClaimTwo(MediaRecoveryPhase.VerifyStage))
        {
            store.VerifyTransferChunk(claim.Prefix.Key, claim.Prefix.Length, claim.VerificationChunk, published: false);
            Assert.IsTrue(archive.TryCommitMediaVerification(claim));
        }
        foreach (var claim in ClaimTwo(MediaRecoveryPhase.Publish))
        {
            store.MoveVerifiedStage(claim.Prefix.Key, claim.Prefix.Length);
            Assert.IsTrue(archive.TryCommitMediaVerification(claim));
        }

        var publishing = ClaimTwo(MediaRecoveryPhase.VerifyPublished);
        var originals = new SharedOriginals(archive, store);
        var completed = await Task.WhenAll(publishing.Select(claim =>
            Task.Run(() => originals.Commit(principal, claim, CancellationToken.None))));
        Assert.IsTrue(completed.All(value => value));
        var first = archive.FindAvailableOriginal(scope, publishing[0].Claim.Revision)!;
        var second = archive.FindAvailableOriginal(scope, publishing[1].Claim.Revision)!;
        Assert.AreEqual(first.Key, second.Key);
        var retired = archive.ReadRetiredOriginals(scope, 0, 10).Single();
        Assert.AreNotEqual(first.Key, retired.Key);
        using (var reader = store.OpenPublishedOriginal(retired.Key, bytes.Length))
        {
            var attempted = originals.Reclaim(scope, 0, 10, CancellationToken.None);
            Assert.AreEqual(1, attempted.Deferred);
            Assert.AreEqual(0L, attempted.ReclaimedBytes);
        }
        var reclaimed = originals.Reclaim(scope, 0, 10, CancellationToken.None);
        Assert.AreEqual(1, reclaimed.ReclaimedPaths);
        Assert.AreEqual((long)bytes.Length, reclaimed.ReclaimedBytes);
        Assert.AreEqual(0, originals.Reclaim(scope, 0, 10, CancellationToken.None).Considered);
        using (var survivor = store.OpenPublishedOriginal(first.Key, first.Length))
        {
            byte[] buffer = new byte[bytes.Length];
            survivor.ReadVerified(first.Chunks.Single(), buffer);
            CollectionAssert.AreEqual(bytes, buffer);
        }
        fixture.MaintainRetention();
        foreach (var claim in publishing)
        {
            Assert.IsTrue(archive.TryCommitMediaVerification(claim));
            Assert.IsFalse(archive.TryCommitMediaVerification(claim with
            {
                Claim = claim.Claim with { AttemptId = claim.Claim.AttemptId + 1 },
            }));
        }

        MessageObservation Attachment(int message, long sourceId) => new(source, message, new(0, message - 15), [(byte)message],
            new PresentMessage("Synthetic original", [new(CapturedMediaKind.Document, sourceId, "application/octet-stream", null,
                bytes.Length, ProtectedLocator: [7])]));

        ArchiveMediaTransfer[] ClaimTwo(MediaRecoveryPhase phase)
        {
            var claims = new[] { archive.TryClaimMediaTransfer(authority, long.MaxValue), archive.TryClaimMediaTransfer(authority, long.MaxValue) };
            Assert.IsTrue(claims.All(claim => claim?.Phase == phase));
            return claims.Select(claim => claim!).ToArray();
        }
    }

    private sealed class SharingOriginalSource(byte[] bytes, byte[] different) : ITelegramOriginalSource
    {
        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            var content = request.SourceId == 83 ? different : bytes;
            int end = request.SourceId == 82 && offset == 0 ? 1024 : content.Length;
            return Task.FromResult(new TelegramOriginalChunk(content[(int)offset..end], end == content.Length, [7]));
        }
    }
}
