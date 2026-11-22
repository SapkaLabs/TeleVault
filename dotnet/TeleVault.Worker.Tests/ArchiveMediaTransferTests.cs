using TeleVault.Platform.Windows;
using System.Collections.Immutable;
using System.Runtime.Versioning;
using Microsoft.Data.Sqlite;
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
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        png.CopyTo(initial, 0);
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
        Assert.AreEqual("image/png", job.Original?.Mime);

        string published = fixture.OriginalPath(available.Key);
        File.Move(published, published + ".missing");
        var originals = new ArchiveOriginals(archive, store);
        Assert.IsFalse(await originals.CopyRangeAsync(new AccountArchive(1, 999), publishing.Claim.Revision,
            0, available.Length, Stream.Null, CancellationToken.None));
        Assert.AreEqual(ArchiveJobStatus.Complete, archive.ReadArchiveJobs(1, null, 0).Single(item => item.Id == job.Id).Status);
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => originals.CopyRangeAsync(publishing.Claim.Scope,
            publishing.Claim.Revision, 0, available.Length, Stream.Null, CancellationToken.None));
        Assert.IsNull(archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision));
        var damaged = archive.ReadArchiveJobs(1, null, 0).Single(item => item.Id == job.Id);
        Assert.AreEqual(ArchiveJobStatus.NeedsAttention, damaged.Status);
        Assert.AreEqual(ArchiveJobCondition.IntegrityRepair, damaged.Condition);
        Assert.AreEqual(RetryArchiveJob.Blocked, archive.RetryJob(1, job.Id));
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
    public void InterruptedAttemptAndRetryBudgetSurviveRestart()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(length: 512);
        var first = fixture.Archive.Metadata.TryClaimMediaTransfer(fixture.Authority, long.MaxValue)!;
        Assert.IsNotNull(first);
        Assert.IsNull(fixture.Archive.Metadata.TryClaimMediaTransfer(fixture.Authority, long.MaxValue));
        fixture.Restart();
        var archive = fixture.Archive.Metadata;
        Assert.IsFalse(archive.TryCommitMediaChunk(first, MediaChunk.FromBytes(0, new byte[512]), complete: true, [1]));
        Assert.IsNull(archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue));

        int[] expectedDelays = [1, 5, 30, 120];
        for (int failures = 1; failures <= 5; failures++)
        {
            var job = archive.ReadArchiveJobs(1, fixture.Authority.Scope.AccountId, 0).Single(job => job.Kind == ArchiveJobKind.Media);
            Assert.AreEqual(failures, job.Failures);
            if (failures == 5)
            {
                Assert.AreEqual(ArchiveJobStatus.NeedsAttention, job.Status);
                Assert.IsNull(archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue));
                Assert.AreEqual(RetryArchiveJob.Missing, archive.RetryJob(2, job.Id));
                fixture.Pause(true);
                Assert.AreEqual(RetryArchiveJob.Blocked, archive.RetryJob(1, job.Id));
                fixture.Pause(false);
                Assert.AreEqual(RetryArchiveJob.Accepted, archive.RetryJob(1, job.Id));
                Assert.AreEqual(0, archive.ReadArchiveJobs(1, null, 0).Single(item => item.Id == job.Id).Failures);
                break;
            }

            Assert.AreEqual(ArchiveJobStatus.RetryScheduled, job.Status);
            int delay = expectedDelays[failures - 1];
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.IsTrue(job.EligibleAt >= now + delay - 1 && job.EligibleAt <= now + delay + delay / 5);
            fixture.MakeRetryDue(job.Id);
            var attempt = archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue)!;
            Assert.IsNotNull(attempt);
            Assert.AreNotEqual(first.Claim.AttemptId, attempt.Claim.AttemptId);
            Assert.AreEqual(first.Prefix.Key, attempt.Prefix.Key);
            archive.DeferMediaTransfer(attempt, null);
        }
    }

    [TestMethod]
    public async Task LiveCaptureCommitsWhileAnOriginalIsWaitingOnItsSource()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(length: 512);
        var archive = fixture.Archive.Metadata;
        var scope = fixture.Authority.Scope;
        var source = new BlockingOriginalClient();
        var owner = new TelegramAccounts(archive, (_, _) => source,
            media: new(archive, fixture.Archive.BinaryStore));
        await owner.StartAsync(CancellationToken.None);
        try
        {
            await source.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(12));
            await source.LiveReadDuringDownload.Task.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.IsFalse(source.AllowDownload.Task.IsCompleted);
            Assert.IsTrue(archive.ReadLiveResume(scope).Receipt >= 2);
        }
        finally
        {
            source.AllowDownload.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
        }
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

    private sealed class BlockingOriginalClient : ITelegramAccountClient, ITelegramLiveSource, ITelegramOriginalSource
    {
        internal TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource LiveReadDuringDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<TelegramLoginReply> VerifyAsync() => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Authorized(101));
        public Task<TelegramLoginReply> SendCodeAsync(string phone) => throw new NotSupportedException();
        public Task<TelegramLoginReply> ResendCodeAsync() => throw new NotSupportedException();
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => throw new NotSupportedException();
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => throw new NotSupportedException();
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => throw new NotSupportedException();
        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<TelegramCommonPosition> ReadCommonPositionAsync() =>
            Task.FromResult(new TelegramCommonPosition(50, 0, 0, DateTime.UnixEpoch.AddDays(1)));

        public Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved)
        {
            if (DownloadStarted.Task.IsCompleted && !AllowDownload.Task.IsCompleted)
                LiveReadDuringDownload.TrySetResult();
            return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false));
        }

        public Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers) =>
            throw new NotSupportedException();

        public async Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            DownloadStarted.TrySetResult();
            await AllowDownload.Task;
            return new TelegramOriginalChunk(new byte[512], true, [1]);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-original-job-");
        private readonly TelegramPeer _peer = new(TelegramPeerKind.Group, 111);
        private readonly WindowsArchiveProfile _profile;
        private readonly string _archiveLocation;
        private TelegramAccountSnapshot _account;

        internal Fixture()
        {
            _profile = new WindowsArchiveProfile(Path.Combine(_root.FullName, "profile"), new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
            _archiveLocation = Path.Combine(_root.FullName, "archive");
            Archive = _profile.Open(_archiveLocation);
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

        internal WindowsArchiveProfile.MountedArchive Archive { get; private set; }
        internal LiveCaptureAuthority Authority => Archive.Metadata.ReadTelegramLivePlan(_account.Scope)!.Authority;
        internal string OriginalPath(MediaObjectKey key) => Path.Combine(_archiveLocation, "media", "originals", key.Value);

        internal void Restart()
        {
            Archive.Dispose();
            Archive = _profile.Open();
        }

        internal void MakeRetryDue(long job)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_archiveLocation, "archive.sqlite3"), Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE archive_jobs SET eligible_at = 0 WHERE id = $job";
            command.Parameters.AddWithValue("$job", job);
            command.ExecuteNonQuery();
        }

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
