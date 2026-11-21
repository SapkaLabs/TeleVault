using System.Collections.Immutable;
using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class ArchiveMediaTransferTests
{
    [TestMethod]
    public async Task InterruptedStagingAndPublishedButUnattachedOriginalRecoverByTheSameKey()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Local media publication requires Windows NTFS.");
        using var fixture = new Fixture();
        var archive = fixture.Archive.Metadata;
        var store = fixture.Archive.BinaryStore;
        byte[] initial = Enumerable.Repeat((byte)35, MediaChunk.MaximumLength).ToArray();
        byte[] tail = [7, 9, 11, 13, 15];
        byte[] expected = [.. initial, .. tail];
        fixture.Enqueue(expected.Length);

        var abandoned = archive.TryClaimMediaTransfer(fixture.Authority, store.AvailableBytes)!;
        var staged = MediaChunk.FromBytes(0, initial);
        store.Stage(abandoned.Prefix.Key, staged, initial);
        fixture.Pause(true);
        Assert.IsFalse(archive.TryCommitMediaChunk(abandoned, staged, complete: false, [1]));
        fixture.Pause(false);

        var source = new SyntheticOriginalSource(initial, tail);
        var downloader = new ArchiveMediaDownloader(archive, store);
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        var publishing = archive.TryClaimMediaTransfer(fixture.Authority, store.AvailableBytes)!;
        Assert.AreEqual(MediaRecoveryPhase.Publish, publishing.Phase);
        Assert.AreEqual(abandoned.Prefix.Key, publishing.Prefix.Key);
        store.MoveVerifiedStage(publishing.Prefix.Key, publishing.Prefix.Length);
        fixture.Pause(true);
        Assert.IsFalse(archive.TryCommitMediaVerification(publishing));
        Assert.IsNull(archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision));

        fixture.Pause(false);
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        Assert.IsNull(archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision));
        Assert.IsTrue(await downloader.DownloadAsync(fixture.Authority, source));
        var available = archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision)!;
        Assert.AreEqual(abandoned.Prefix.Key, available.Key);
        using var bytes = new MemoryStream();
        await store.CopyPublishedRangeAsync(available, 0, available.Length, bytes, CancellationToken.None);
        CollectionAssert.AreEqual(expected, bytes.ToArray());
        CollectionAssert.AreEqual(new[] { 0L, (long)MediaChunk.MaximumLength }, source.Offsets);
        var job = archive.ReadArchiveJobs(1, null, 0).Single(job => job.Kind == ArchiveJobKind.Media);
        Assert.AreEqual(ArchiveJobStatus.Complete, job.Status);
        Assert.AreEqual(publishing.Claim.Revision.Value, job.Original?.Id);
    }

    [TestMethod]
    public void StoragePressureRequiresTheResumeMarginForOnlyTheScopedJob()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Local media publication requires Windows NTFS.");
        using var fixture = new Fixture();
        fixture.Enqueue(length: 512);
        var archive = fixture.Archive.Metadata;
        Assert.IsNull(archive.TryClaimMediaTransfer(fixture.Authority, freeBytes: 0));
        var job = archive.ReadArchiveJobs(1, null, 0).Single(job => job.Kind == ArchiveJobKind.Media);
        Assert.AreEqual(ArchiveJobStatus.Waiting, job.Status);
        Assert.AreEqual(ArchiveJobCondition.StoragePressure, job.Condition);
        Assert.AreEqual(RetryArchiveJob.Missing, archive.RecheckMediaStorage(2, job.Id, freeBytes: long.MaxValue));
        Assert.AreEqual(RetryArchiveJob.Blocked, archive.RecheckMediaStorage(1, job.Id, freeBytes: 640L * 1024 * 1024));
        Assert.AreEqual(RetryArchiveJob.Accepted, archive.RecheckMediaStorage(1, job.Id, freeBytes: 640L * 1024 * 1024 + 512));
        Assert.AreEqual(ArchiveJobStatus.Ready, archive.ReadArchiveJobs(1, null, 0).Single(job => job.Kind == ArchiveJobKind.Media).Status);
    }

    [TestMethod]
    public void RefreshedTelegramReferenceMustPreserveTheIntendedFileAndVariant()
    {
        var original = Location(id: 12, thumb: "x", [1, 2]);
        Assert.IsTrue(original.IsSameVariant(Location(id: 12, thumb: "x", [3, 4])));
        Assert.IsFalse(original.IsSameVariant(Location(id: 13, thumb: "x", [3, 4])));
        Assert.IsFalse(original.IsSameVariant(Location(id: 12, thumb: "m", [3, 4])));
    }

    private static TelegramOriginalLocation Location(long id, string thumb, byte[] fileReference)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(4);
        new InputPhotoFileLocation { id = id, access_hash = 1000, thumb_size = thumb, file_reference = fileReference }.WriteTL(writer);
        writer.Flush();
        return TelegramOriginalLocation.Read(bytes.ToArray());
    }

    private sealed class SyntheticOriginalSource(byte[] first, byte[] second) : ITelegramOriginalSource
    {
        internal List<long> Offsets { get; } = [];
        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Offsets.Add(offset);
            return Task.FromResult(offset == 0 ? new TelegramOriginalChunk(first, false, [1]) : new TelegramOriginalChunk(second, true, [2]));
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-original-job-");
        private readonly TelegramPeer _peer = new(TelegramPeerKind.Group, 111);
        private TelegramAccountSnapshot _account;

        internal Fixture()
        {
            Archive = new WindowsArchiveProfile(Path.Combine(_root.FullName, "profile")).Open();
            var metadata = Archive.Metadata;
            Guid registration = Guid.NewGuid();
            Assert.IsTrue(metadata.TrySaveTelegramRegistration(1, null, registration));
            var created = metadata.CreateTelegramAccount(1, "Synthetic original owner");
            _account = metadata.TrySaveTelegramAuthorization(created, created.Authorization with
            {
                Generation = 1, Registration = registration, TelegramUser = 101, Phase = new TelegramAccountPhase.Connected(false),
            })!;
            Assert.IsTrue(metadata.TryPublishTelegramDiscovery(Authority, [new DiscoveredTelegramChat(_peer, "Synthetic originals chat")]));
            var chat = metadata.ReadTelegramCatalog(_account.Scope, 0, "").Chats.Single();
            Assert.IsNotNull(metadata.TrySetTelegramSelection(_account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]));
        }

        internal WindowsArchiveProfile.MountedArchive Archive { get; }
        internal LiveCaptureAuthority Authority => Archive.Metadata.ReadTelegramLivePlan(_account.Scope)!.Authority;

        internal void Enqueue(long length)
        {
            var original = new CapturedMedia(CapturedMediaKind.Document, 777, "application/octet-stream", "synthetic.bin", length,
                ImmutableArray.Create<byte>(1));
            var observed = new MessageObservation(_peer, 1, new SourceTransition(0, 10), [9], new PresentMessage("Synthetic", [original]));
            Assert.AreEqual(CaptureCommit.Committed, Archive.Metadata.CommitLive(new LiveCaptureBatch(Authority, 0, Guid.NewGuid(), null, [observed])));
        }

        internal void Pause(bool paused) => _account = Archive.Metadata.TrySaveTelegramAuthorization(_account,
            _account.Authorization with { WasPaused = paused, Phase = new TelegramAccountPhase.Connected(paused) })!;

        public void Dispose()
        {
            Archive.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
