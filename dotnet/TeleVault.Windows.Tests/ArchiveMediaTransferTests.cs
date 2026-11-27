using TeleVault.Application;
using TeleVault.Platform.Windows;
using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Diagnostics;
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
        var clock = new ManualDownloadClock();
        var downloads = new RecentMediaDownloads(clock);
        var downloader = new ArchiveMediaDownloader(archive, store, mediaDownloads: downloads);
        var downloadAuthority = fixture.Authority;
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        Assert.AreEqual((initial.Length / 30L, (DateTimeOffset?)clock.GetUtcNow()), downloads.Read(downloadAuthority));
        Assert.AreEqual((0L, (DateTimeOffset?)null), downloads.Read(downloadAuthority with { Scope = new AccountArchive(1, 999) }));
        var reader = new ReaderOperations(archive, store, "synthetic", "", clock, mediaDownloads: downloads);
        DashboardMediaWork ReadMedia() => reader.Dashboard(PrincipalFixture.Local(1), 1).Accounts.Single().Media!;
        var receiving = ReadMedia();
        Assert.AreEqual(0, receiving.Verified);
        Assert.AreEqual(initial.Length / 30L, receiving.BytesPerSecond);
        Assert.AreEqual(new DashboardMediaActivity(DashboardMediaPhase.Receiving, initial.Length, expected.Length,
            clock.GetUtcNow(), ReceivingFiles: 1), receiving.Activity);
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        Assert.AreEqual(DashboardMediaPhase.Verifying, ReadMedia().Activity!.Phase);
        Assert.AreEqual(0, ReadMedia().Verified);
        Assert.AreEqual(expected.Length / 30L, ReadMedia().BytesPerSecond);
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        var publishing = archive.TryClaimMediaTransfer(fixture.Authority, store.AvailableBytes)!;
        Assert.AreEqual(MediaRecoveryPhase.Publish, publishing.Phase);
        Assert.AreEqual(abandoned.Prefix.Key, publishing.Prefix.Key);
        store.MoveVerifiedStage(publishing.Prefix.Key, publishing.Prefix.Length);
        fixture.Pause(true);
        Assert.IsFalse(archive.TryCommitMediaVerification(publishing));
        Assert.IsNull(archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision));

        fixture.Pause(false);
        Assert.AreEqual((0L, (DateTimeOffset?)null), downloads.Read(fixture.Authority));
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        Assert.IsNull(archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision));
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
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
        Assert.AreEqual(1, ReadMedia().Verified);
        Assert.AreEqual(DashboardMediaPhase.Idle, ReadMedia().Activity!.Phase);
        var lastData = clock.GetUtcNow();
        clock.Now += TimeSpan.FromSeconds(30).Ticks;
        Assert.AreEqual((0L, (DateTimeOffset?)lastData), downloads.Read(downloadAuthority));
        downloads.Record(fixture.Authority, 60);
        Assert.AreEqual(2L, ReadMedia().BytesPerSecond);
        clock.Now += TimeSpan.FromSeconds(30).Ticks;
        Assert.AreEqual(0L, ReadMedia().BytesPerSecond);

        string published = fixture.OriginalPath(available.Key);
        File.Move(published, published + ".missing");
        var originals = new ArchiveOriginals(archive, store);
        Assert.IsFalse(await originals.CopyRangeAsync(PrincipalFixture.Local(1), new AccountArchive(1, 999), publishing.Claim.Revision,
            0, available.Length, Stream.Null, CancellationToken.None));
        Assert.AreEqual(ArchiveJobStatus.Complete, archive.ReadArchiveJobs(1, null, 0).Single(item => item.Id == job.Id).Status);
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => originals.CopyRangeAsync(PrincipalFixture.Local(1), publishing.Claim.Scope,
            publishing.Claim.Revision, 0, available.Length, Stream.Null, CancellationToken.None));
        Assert.IsNull(archive.FindAvailableOriginal(publishing.Claim.Scope, publishing.Claim.Revision));
        var damaged = archive.ReadArchiveJobs(1, null, 0).Single(item => item.Id == job.Id);
        Assert.AreEqual(ArchiveJobStatus.NeedsAttention, damaged.Status);
        Assert.AreEqual(ArchiveJobCondition.OriginalMissing, damaged.Condition);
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
    public async Task SchedulerDownloadsThreeDistinctOriginalsAndWakesAfterProgress()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, 512, 512, 512);
        var archive = fixture.Archive.Metadata;
        var source = new BlockingOriginalClient();
        var owner = new TelegramAccounts(archive, (_, _) => source,
            media: new(archive, fixture.Archive.BinaryStore));
        await owner.StartAsync(CancellationToken.None);
        try
        {
            await source.ThreeDownloadsStarted.Task.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.AreEqual(3, source.Requests.Distinct().Count());
            Assert.AreEqual(3, archive.ReadArchiveJobs(1, null, 0)
                .Count(job => job is { Kind: ArchiveJobKind.Media, Status: ArchiveJobStatus.Running }));

            long released = Stopwatch.GetTimestamp();
            source.AllowDownload.TrySetResult();
            while (archive.ReadArchiveJobs(1, null, 0)
                       .Count(job => job is { Kind: ArchiveJobKind.Media, Status: ArchiveJobStatus.Complete }) < 4 &&
                   Stopwatch.GetElapsedTime(released) < TimeSpan.FromSeconds(4))
                await Task.Delay(15);

            Assert.AreEqual(4, archive.ReadArchiveJobs(1, null, 0)
                .Count(job => job is { Kind: ArchiveJobKind.Media, Status: ArchiveJobStatus.Complete, Original: not null }));
            CollectionAssert.AreEquivalent(new long[] { 777, 778, 779, 780 }, source.Requests.ToArray());
        }
        finally
        {
            source.AllowDownload.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task SlowOriginalDoesNotHoldTwoDownloadSlotsIdle()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, 512, 512, 512, 512, 512);
        var archive = fixture.Archive.Metadata;
        var slow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new BlockingOriginalClient(async (request, _) =>
        {
            if (request.SourceId == 777)
            {
                enteredSlow.TrySetResult();
                await slow.Task;
            }
            return new TelegramOriginalChunk(new byte[512], true, [1]);
        });
        var owner = new TelegramAccounts(archive, (_, _) => source,
            media: new(archive, fixture.Archive.BinaryStore));
        await owner.StartAsync(CancellationToken.None);
        try
        {
            await enteredSlow.Task.WaitAsync(TimeSpan.FromSeconds(12));
            long started = Stopwatch.GetTimestamp();
            int verified;
            do
            {
                verified = archive.ReadArchiveJobs(1, null, 0)
                    .Count(job => job is { Kind: ArchiveJobKind.Media, Status: ArchiveJobStatus.Complete, Original: not null });
                if (verified == 5)
                    break;
                await Task.Delay(15);
            } while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
            Assert.AreEqual(5, verified, "A blocked original must leave the other slots available until the queue is drained.");
        }
        finally
        {
            slow.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task SchedulerFinishesOriginalsWhileHistoryIsBlocked()
    {
        using var fixture = new Fixture();
        const int originals = 8;
        fixture.Enqueue(512, Enumerable.Repeat(512L, originals - 1).ToArray());
        var archive = fixture.Archive.Metadata;
        var historyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowHistory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new BlockingOriginalClient(readHistory: async request =>
        {
            historyStarted.TrySetResult();
            await allowHistory.Task;
            return new(request, 0, 0, []);
        });
        var owner = new TelegramAccounts(archive, (_, _) => source,
            media: new(archive, fixture.Archive.BinaryStore));
        await owner.StartAsync(CancellationToken.None);
        try
        {
            source.AllowDownload.TrySetResult();
            await historyStarted.Task.WaitAsync(TimeSpan.FromSeconds(12));
            long started = Stopwatch.GetTimestamp();
            int published;
            do
            {
                published = archive.ReadArchiveJobs(1, null, 0)
                    .Count(job => job is { Kind: ArchiveJobKind.Media, Status: ArchiveJobStatus.Complete, Original: not null });
                if (published == originals)
                    break;
                await Task.Delay(15);
            } while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(4));

            Assert.AreEqual(originals, published, "A blocked history page must leave media slots available to publish originals.");
            Assert.AreEqual(ArchiveJobStatus.Running, archive.ReadArchiveJobs(1, null, 0)
                .Single(job => job.Kind == ArchiveJobKind.Backfill).Status);
        }
        finally
        {
            allowHistory.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task FloodWaitStopsRefillingTheAccountsDownloadSlots()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, 512, 512, 512);
        var archive = fixture.Archive.Metadata;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raiseFlood = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryAt = DateTimeOffset.UtcNow.AddMinutes(10);
        var source = new BlockingOriginalClient(async (request, _) =>
        {
            if (request.SourceId == 777)
            {
                await raiseFlood.Task;
                throw new TelegramCaptureUnavailableException(retryAt, floodWait: true);
            }
            await release.Task;
            return new TelegramOriginalChunk(new byte[512], true, [1]);
        });
        var owner = new TelegramAccounts(archive, (_, _) => source,
            media: new(archive, fixture.Archive.BinaryStore));
        await owner.StartAsync(CancellationToken.None);
        try
        {
            await source.ThreeDownloadsStarted.Task.WaitAsync(TimeSpan.FromSeconds(12));
            raiseFlood.TrySetResult();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            ArchiveJobView[] ReadMediaJobs() => archive.ReadArchiveJobs(1, null, 0)
                .Where(job => job.Kind == ArchiveJobKind.Media).ToArray();
            while (!ReadMediaJobs().Any(job => job.Condition == ArchiveJobCondition.Telegram))
                await Task.Delay(15, deadline.Token);

            release.TrySetResult();
            while (ReadMediaJobs().Any(job => job.Status == ArchiveJobStatus.Running))
                await Task.Delay(15, deadline.Token);

            var jobs = ReadMediaJobs();
            Assert.AreEqual(3, source.Requests.Count);
            Assert.AreEqual(2, jobs.Count(job => job.Progress == 512));
            Assert.AreEqual(1, jobs.Count(job => job is { Status: ArchiveJobStatus.Ready, Progress: 0 }));
            Assert.IsTrue(jobs.Single(job => job.Condition == ArchiveJobCondition.Telegram).EligibleAt >= retryAt.ToUnixTimeSeconds());
        }
        finally
        {
            raiseFlood.TrySetResult();
            release.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task RepeatedFileTimeoutsBackOffAndLeaveOtherOriginalsRunnable()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(MediaChunk.MaximumLength + 512, 512);
        var archive = fixture.Archive.Metadata;
        var store = fixture.Archive.BinaryStore;
        var downloader = new ArchiveMediaDownloader(archive, store);
        bool timeOut = true;
        var source = new BlockingOriginalClient((request, offset) =>
        {
            if (request.Length > MediaChunk.MaximumLength && offset == 0)
                return Task.FromResult(new TelegramOriginalChunk(new byte[MediaChunk.MaximumLength], false, [1]));
            if (request.Length > MediaChunk.MaximumLength && timeOut)
                throw new TelegramCaptureUnavailableException(DateTimeOffset.UtcNow.AddMinutes(1), phase: DiagnosticPhase.FileRequest,
                    rpcCode: -503, rpcReason: TelegramRpcReason.RpcTimeout);
            return Task.FromResult(new TelegramOriginalChunk(new byte[512], true, [1]));
        });
        Task<bool> Turn() => downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source);
        ArchiveJobView[] MediaJobs() => archive.ReadArchiveJobs(1, null, 0).Where(job => job.Kind == ArchiveJobKind.Media).ToArray();

        Assert.IsTrue(await Turn());
        long failing = MediaJobs().Single(job => job.Progress == MediaChunk.MaximumLength).Id;
        int[] delays = [60, 300, 900, 3600];
        for (int failure = 0; failure <= delays.Length; failure++)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.IsTrue(await Turn());
            var job = MediaJobs().Single(job => job.Id == failing);
            Assert.AreEqual(failure + 1, job.Failures);
            Assert.AreEqual((long)MediaChunk.MaximumLength, job.Progress);
            if (failure == delays.Length)
            {
                Assert.AreEqual(ArchiveJobStatus.NeedsAttention, job.Status);
                Assert.AreEqual(0L, job.EligibleAt);
                break;
            }

            Assert.AreEqual(ArchiveJobStatus.RetryScheduled, job.Status);
            Assert.IsTrue(job.EligibleAt >= now + delays[failure] && job.EligibleAt <= now + delays[failure] * 6 / 5 + 2);
            if (failure == 0)
            {
                fixture.Restart();
                archive = fixture.Archive.Metadata;
                downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);
                Assert.AreEqual(job.EligibleAt, MediaJobs().Single(item => item.Id == failing).EligibleAt);
                for (int i = 0; i < 4; i++)
                    Assert.IsTrue(await Turn());
                Assert.AreEqual(ArchiveJobStatus.Complete, MediaJobs().Single(item => item.Id != failing).Status);
            }
            else
            {
                Assert.IsFalse(await Turn());
            }
            fixture.MakeRetryDue(failing);
        }

        Assert.IsFalse(await Turn());
        Assert.AreEqual(RetryArchiveJob.Accepted, archive.RetryJob(1, failing));
        timeOut = false;
        Assert.IsTrue(await Turn());
        var resumed = MediaJobs().Single(job => job.Id == failing);
        Assert.AreEqual(0, resumed.Failures);
        Assert.AreEqual(MediaChunk.MaximumLength + 512L, resumed.Progress);
    }

    [TestMethod]
    public void FloodWaitSurvivesRestartAndResumesAtTheCommittedOffset()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(MediaChunk.MaximumLength + 512, 512);
        var archive = fixture.Archive.Metadata;
        DashboardMediaActivity ReadActivity() => archive.ReadDashboardAccounts(1, PrincipalFixture.Local(1).ApplicationUser)
            .Single().Media!.Activity!;
        Assert.AreEqual(DashboardMediaPhase.Queued, ReadActivity().Phase);
        var first = archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue)!;
        var initial = MediaChunk.FromBytes(0, new byte[MediaChunk.MaximumLength]);
        fixture.Archive.BinaryStore.Stage(first.Prefix.Key, initial, new byte[MediaChunk.MaximumLength]);
        Assert.IsTrue(archive.TryCommitMediaChunk(first, initial, complete: false, [1]));

        var next = archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue)!;
        var until = DateTimeOffset.UtcNow.AddHours(1);
        archive.DeferMediaTransfer(next, ArchiveJobCondition.Telegram, until);
        Assert.IsNull(archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue));
        var scheduled = ReadActivity();
        Assert.AreEqual(DashboardMediaPhase.RetryWait, scheduled.Phase);
        Assert.AreEqual(until.ToUnixTimeSeconds() + (until.Ticks % TimeSpan.TicksPerSecond == 0 ? 0 : 1),
            scheduled.RetryAt!.Value.ToUnixTimeSeconds());
        fixture.Restart();
        archive = fixture.Archive.Metadata;
        Assert.IsNull(archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue));
        Assert.AreEqual(scheduled, ReadActivity());
        fixture.MakeRetryDue(next.Claim.JobId);

        var resumed = archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue)!;
        Assert.AreEqual(next.Prefix.Key, resumed.Prefix.Key);
        CollectionAssert.AreEqual(next.Prefix.Digest.ToArray(), resumed.Prefix.Digest.ToArray());
        Assert.AreEqual((long)MediaChunk.MaximumLength, resumed.Prefix.Length);
        Assert.AreNotEqual(next.Claim.AttemptId, resumed.Claim.AttemptId);
        Assert.IsNotNull(archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue));
        Assert.AreEqual(new DashboardMediaActivity(DashboardMediaPhase.Receiving, MediaChunk.MaximumLength,
            MediaChunk.MaximumLength + 1024, ReceivingFiles: 2), ReadActivity());
    }

    [TestMethod]
    public void PausingFencesEachParallelMediaClaim()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, 512, 512, 512);
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var claims = Enumerable.Range(0, 3)
            .Select(_ => archive.TryClaimMediaTransfer(authority, long.MaxValue)!).ToArray();
        Assert.AreEqual(3, claims.Select(claim => claim.Claim.JobId).Distinct().Count());
        Assert.IsNull(archive.TryClaimMediaTransfer(authority, long.MaxValue));

        fixture.Pause(true);
        var chunk = MediaChunk.FromBytes(0, new byte[512]);
        foreach (var claim in claims)
            Assert.IsFalse(archive.TryCommitMediaChunk(claim, chunk, complete: true, [1]));
        Assert.IsNull(archive.TryClaimMediaTransfer(authority, long.MaxValue));

        fixture.Pause(false);
        foreach (var prior in claims)
        {
            var resumed = archive.TryClaimMediaTransfer(fixture.Authority, long.MaxValue)!;
            Assert.AreEqual(prior.Prefix.Key, resumed.Prefix.Key);
            Assert.AreNotEqual(prior.Claim.AttemptId, resumed.Claim.AttemptId);
        }
    }

    private sealed class ManualDownloadClock : TimeProvider
    {
        private static readonly DateTimeOffset Epoch = new(2030, 3, 4, 5, 6, 7, TimeSpan.Zero);
        public long Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Epoch.AddTicks(Now);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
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

    private sealed class BlockingOriginalClient(Func<TelegramOriginalRequest, long, Task<TelegramOriginalChunk>>? read = null,
        Func<TelegramHistoryRequest, Task<TelegramHistoryPage>>? readHistory = null)
        : ITelegramAccountClient, ITelegramLiveSource, ITelegramOriginalSource, ITelegramHistorySource
    {
        internal TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource LiveReadDuringDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ThreeDownloadsStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ConcurrentQueue<long> Requests { get; } = new();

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

        public Task<TelegramHistoryPage> ReadHistoryAsync(TelegramHistoryRequest request, ImmutableArray<byte> peers) =>
            readHistory?.Invoke(request) ?? Task.FromResult(new TelegramHistoryPage(request, 0, 0, []));

        public async Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Requests.Enqueue(request.SourceId);
            if (Requests.Count == 3)
                ThreeDownloadsStarted.TrySetResult();
            DownloadStarted.TrySetResult();
            if (read is not null)
                return await read(request, offset);
            await AllowDownload.Task;
            return new TelegramOriginalChunk(new byte[512], true, [1]);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-original-job-");
        private readonly TelegramPeer _peer = new(TelegramPeerKind.Group, 111);
        private readonly LocalArchive _profile;
        private readonly string _archiveLocation;
        private TelegramAccountSnapshot _account;

        internal Fixture()
        {
            _archiveLocation = Path.Combine(_root.FullName, "archive");
            _profile = new LocalArchive(_archiveLocation, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
            Archive = _profile.Open();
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

        internal LocalArchive.MountedArchive Archive { get; private set; }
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
                DataSource = Path.Combine(_archiveLocation, "database", "archive.sqlite3"), Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE ArchiveJob SET EligibleAt = 0 WHERE Id = $job";
            command.Parameters.AddWithValue("$job", job);
            command.ExecuteNonQuery();
        }

        internal void Enqueue(long length, params long[] additionalLengths)
        {
            long[] lengths = [length, .. additionalLengths];
            var originals = lengths.Select((size, index) => new CapturedMedia(CapturedMediaKind.Document, 777 + index,
                "application/octet-stream", "synthetic.bin", size, ImmutableArray.Create<byte>(1)));
            var observed = new MessageObservation(_peer, 1, new SourceTransition(0, 10), [9], new PresentMessage("Synthetic", [.. originals]));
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
