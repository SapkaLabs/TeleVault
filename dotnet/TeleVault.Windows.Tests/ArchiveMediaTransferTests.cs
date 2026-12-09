using TeleVault.Application;
using TeleVault.Platform.Windows;
using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class ArchiveMediaTransferTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public async Task StaleTransferReplyCannotOverrideCurrentChatAccess(int reply)
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512);
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var source = new AccessAwareOriginalSource(new(TelegramPeerKind.Group, 111))
        {
            StaleFailure = reply switch
            {
                0 => (TelegramChatReadAccess.Unknown, new TelegramOriginalChatAccessDeniedException()),
                1 => (TelegramChatReadAccess.Denied, new TelegramOriginalUnavailableException()),
                2 => (TelegramChatReadAccess.Denied, new TelegramOriginalAmbiguousException()),
                _ => (TelegramChatReadAccess.Unknown, new TelegramOriginalAmbiguousException()),
            },
            Latest = reply == 3 ? TelegramChatReadAccess.Denied : null,
        };
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(authority), authority, source));
        var job = archive.ReadArchiveJobs(1, null, 0).Single(job => job.Kind == ArchiveJobKind.Media);
        Assert.AreEqual(ArchiveJobStatus.Waiting, job.Status);
        Assert.AreEqual(reply == 0 ? ArchiveJobCondition.ChatAccessUnconfirmed : ArchiveJobCondition.WaitingForChatAccess,
            job.Condition);
        Assert.AreEqual(0, job.Failures);
        Assert.AreEqual(0, job.Progress);
    }

    [TestMethod]
    public async Task AnUnresponsiveAccessProbeLeavesOtherChatsEligible()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive.Metadata;
        var first = archive.TryClaimTelegramHistory(fixture.Authority)!;
        Assert.IsTrue(archive.TryCommitTelegramHistory(first, new(first.Request, 0, 0, [])));
        fixture.Enqueue(512);
        var other = new TelegramPeer(TelegramPeerKind.Group, 112);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(fixture.Authority, [new(other, "Another synthetic chat")]));
        var catalog = archive.ReadTelegramCatalog(fixture.Authority.Scope, 0, "Another synthetic chat");
        Assert.IsNotNull(archive.TrySetTelegramSelection(fixture.Authority.Scope, catalog.Revisions.Desired,
            [new(catalog.Chats.Single().Id, true)]));
        var authority = fixture.Authority;
        var history = archive.TryClaimTelegramHistory(authority)!;
        Assert.AreEqual(other, history.Request.Peer);
        var media = new CapturedMedia(CapturedMediaKind.Document, 801, "application/octet-stream", "synthetic.bin", 512, [1]);
        var message = new MessageObservation(other, 9, null, [2], new PresentMessage("Synthetic file", [media]));
        Assert.IsTrue(archive.TryCommitTelegramHistory(history, new(history.Request, 9, 9, [message])));

        var pending = new TaskCompletionSource<TelegramChatReadAccess>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ScopedProbeSource(other, pending.Task);
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var observed = new TaskCompletionSource<TelegramCaptureUnavailableException>(TaskCreationOptions.RunContinuationsAsynchronously);
        var budget = new TelegramRequestBudget(TimeSpan.FromMilliseconds(50), TimeProvider.System, CancellationToken.None,
            () =>
            {
                if (observed.Task.IsCompletedSuccessfully)
                    throw observed.Task.Result;
            });
        try
        {
            Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source, budget, wait => observed.TrySetResult(wait)));
            var waiting = archive.ReadArchiveJobs(1, null, 0).Single(job => job.Condition == ArchiveJobCondition.ChatAccessUnconfirmed);
            Assert.AreEqual(0, waiting.Failures);
            Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source, budget));
            CollectionAssert.AreEqual(new[] { other }, source.Transfers.ToArray());
            var until = DateTimeOffset.UtcNow.AddMinutes(1);
            pending.TrySetException(new TelegramCaptureUnavailableException(until, floodWait: true));
            Assert.AreEqual(until, (await observed.Task.WaitAsync(TimeSpan.FromSeconds(5))).RetryAt);
            fixture.MakeRetryDue(waiting.Id);
            int probeCount = source.Probes;
            await Assert.ThrowsExactlyAsync<TelegramCaptureUnavailableException>(() =>
                downloader.DownloadAsync(runtime, authority, source, budget));
            Assert.AreEqual(probeCount, source.Probes);
        }
        finally { pending.TrySetResult(TelegramChatReadAccess.Unknown); }
    }

    [TestMethod]
    public async Task UnresponsiveFileSettlesItsRetryBeforeClientReplacement()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, 512);
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var pending = new TaskCompletionSource<TelegramOriginalChunk>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new BlockingOriginalClient((request, _) => request.SourceId == 777
            ? pending.Task : Task.FromResult(new TelegramOriginalChunk(new byte[512], true, [1])));
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var budget = new TelegramRequestBudget(TimeSpan.FromMilliseconds(50), TimeProvider.System, CancellationToken.None);
        try
        {
            await Assert.ThrowsExactlyAsync<TelegramCaptureRequestTimeoutException>(() =>
                downloader.DownloadAsync(runtime, authority, source, budget));
            var scheduled = archive.ReadArchiveJobs(1, null, 0).Single(job => job.Condition == ArchiveJobCondition.AmbiguousMediaFailure);
            Assert.AreEqual(1, scheduled.Failures);
            Assert.AreEqual(ArchiveJobStatus.RetryScheduled, scheduled.Status);
            Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));
            CollectionAssert.AreEqual(new long[] { 777, 778 }, source.Requests.ToArray());
        }
        finally
        {
            pending.TrySetResult(new TelegramOriginalChunk(new byte[512], true, [1]));
        }
    }

    [TestMethod]
    public async Task UnconfirmedChatAccessDefersThePeerWithoutSpendingAFileRetry()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, 512);
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var source = new AccessAwareOriginalSource(new(TelegramPeerKind.Group, 111))
        {
            Access = TelegramChatReadAccess.Unknown,
        };
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);

        Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));
        Assert.IsFalse(await downloader.DownloadAsync(runtime, authority, source));
        Assert.IsEmpty(source.Offsets);
        var jobs = archive.ReadArchiveJobs(1, null, 0).Where(job => job.Kind == ArchiveJobKind.Media).ToArray();
        var awaitingAccess = jobs.Single(job => job.Condition == ArchiveJobCondition.ChatAccessUnconfirmed);
        Assert.AreEqual(0, awaitingAccess.Failures);
        Assert.HasCount(1, jobs.Where(job => job.Status == ArchiveJobStatus.Ready).ToArray());

        source.Access = TelegramChatReadAccess.Readable;
        fixture.MakeRetryDue(awaitingAccess.Id);
        Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));
        CollectionAssert.AreEqual(new[] { 0L }, source.Offsets.ToArray());
    }

    [TestMethod]
    public async Task AccessWaitResumesAfterRestartAndKeepsRevisionUnavailableSeparate()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(MediaChunk.MaximumLength + 512, 512, 512);
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var reader = PrincipalFixture.Local(authority.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 111);
        long chat = archive.ReadTelegramCatalog(authority.Scope, 0, "").Chats.Single().Id;
        var source = new AccessAwareOriginalSource(peer);
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);

        Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));
        source.Access = TelegramChatReadAccess.Denied;
        for (int turn = 0; turn < 3; turn++)
            Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));

        CollectionAssert.AreEqual(new long[] { 0 }, source.Offsets.ToArray());
        var blocked = archive.ReadArchiveJobs(1, null, 0).Where(job => job.Kind == ArchiveJobKind.Media).ToArray();
        Assert.HasCount(3, blocked);
        Assert.IsTrue(blocked.All(job => job.Condition == ArchiveJobCondition.WaitingForChatAccess));
        Assert.AreEqual((long)MediaChunk.MaximumLength, blocked[0].Progress);
        Assert.AreEqual(0, blocked[0].Failures);

        fixture.Restart();
        archive = fixture.Archive.Metadata;
        authority = fixture.Authority;
        runtime = AccessAdmission.ResolveRuntime(authority);
        downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);
        source.Access = TelegramChatReadAccess.Readable;
        for (int turn = 0; turn < 16 && await downloader.DownloadAsync(runtime, authority, source); turn++) { }
        var media = new ReaderOperations(archive, fixture.Archive.BinaryStore, "synthetic", "")
            .MessageInformation(reader, authority.Scope, new(chat, 1)).Media;
        Assert.AreEqual(ReaderMediaAvailability.Available, media[0].State);
        Assert.AreEqual(ArchiveJobCondition.SourceRevisionUnavailable, media[1].Condition);
        Assert.AreEqual(ReaderMediaAvailability.Available, media[2].State);
        archive.MaintainArchiveRetention(100, 1000);
        Assert.IsFalse(archive.ReadArchiveJobs(1, null, 0).Any(job => job.Condition == ArchiveJobCondition.SourceRevisionUnavailable));
        var retained = new ReaderOperations(archive, fixture.Archive.BinaryStore, "synthetic", "")
            .MessageInformation(reader, authority.Scope, new(chat, 1)).Media;
        Assert.AreEqual(ArchiveJobCondition.SourceRevisionUnavailable, retained[1].Condition);
        Assert.IsFalse(await downloader.DownloadAsync(runtime, authority, source));
        CollectionAssert.AreEqual(new long[] { 0, MediaChunk.MaximumLength, 0, 0 }, source.Offsets.ToArray());
    }

    [TestMethod]
    public async Task AccessRestorationPagesAndIgnoresStaleOrRepeatedEvidence()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512, Enumerable.Repeat(512L, 98).ToArray());
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var source = new AccessAwareOriginalSource(new TelegramPeer(TelegramPeerKind.Group, 111))
        {
            DenyDuringTransfer = true,
        };
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);

        for (int turn = 0; turn < 99; turn++)
            Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(authority), authority, source));
        CollectionAssert.AreEqual(new long[] { 0 }, source.Offsets.ToArray());
        var originalJobs = archive.ReadArchiveJobs(1, null, 0).Where(job => job.Kind == ArchiveJobKind.Media).ToArray();
        Assert.HasCount(99, originalJobs);
        Assert.IsTrue(originalJobs.All(job => job.Status == ArchiveJobStatus.Waiting && job.Failures == 0));

        var target = archive.ReadWaitingMediaChats(authority, 0).Single();
        Assert.IsFalse(archive.WakeMediaChat(authority, target, source.KnownChatReadAccess(target.Peer)));
        source.Access = TelegramChatReadAccess.Readable;
        Assert.IsTrue(archive.WakeMediaChat(authority, target, source.KnownChatReadAccess(target.Peer)));
        Assert.HasCount(35, archive.ReadArchiveJobs(1, null, 0).Where(job => job.Condition == ArchiveJobCondition.WaitingForChatAccess).ToArray());

        fixture.Restart();
        archive = fixture.Archive.Metadata;
        authority = fixture.Authority;
        Assert.AreEqual(target.Peer, archive.ReadWaitingMediaChats(authority, 0).Single().Peer);
        Assert.IsTrue(archive.WakeMediaChat(authority, target, source.KnownChatReadAccess(target.Peer)));
        Assert.IsFalse(archive.WakeMediaChat(authority, target, source.KnownChatReadAccess(target.Peer)));
        CollectionAssert.AreEqual(originalJobs.Select(job => job.Id).ToArray(),
            archive.ReadArchiveJobs(1, null, 0).Where(job => job.Kind == ArchiveJobKind.Media && job.Status == ArchiveJobStatus.Ready)
                .Select(job => job.Id).ToArray());
    }

    [TestMethod]
    public async Task CaptionEditKeepsExhaustedBudgetButReplacementIsEligible()
    {
        using var fixture = new Fixture();
        fixture.Enqueue(512);
        var archive = fixture.Archive.Metadata;
        var authority = fixture.Authority;
        var downloader = new ArchiveMediaDownloader(archive, fixture.Archive.BinaryStore);
        var source = new BlockingOriginalClient((request, _) => request.SourceId == 777
            ? throw new TelegramOriginalAmbiguousException()
            : Task.FromResult(new TelegramOriginalChunk(new byte[512], true, [1])));
        Task<bool> Turn() => downloader.DownloadAsync(AccessAdmission.ResolveRuntime(authority), authority, source);
        long first = archive.ReadArchiveJobs(1, null, 0).Single(job => job.Kind == ArchiveJobKind.Media).Id;
        for (int failure = 0; failure < 5; failure++)
        {
            Assert.IsTrue(await Turn());
            if (failure < 4)
                fixture.MakeRetryDue(first);
        }
        Assert.AreEqual(ArchiveJobCondition.AutomaticRetriesStopped,
            archive.ReadArchiveJobs(1, null, 0).Single(job => job.Id == first).Condition);

        fixture.EditAttachment(777, 11);
        Assert.IsTrue(await Turn());
        Assert.IsFalse(await Turn());
        Assert.HasCount(5, source.Requests);
        Assert.HasCount(2, archive.ReadArchiveJobs(1, null, 0)
            .Where(job => job.Condition == ArchiveJobCondition.AutomaticRetriesStopped).ToArray());

        fixture.EditAttachment(979, 12);
        Assert.IsTrue(await Turn());
        Assert.HasCount(6, source.Requests);
        Assert.AreEqual(979L, source.Requests.Last());
    }

    [TestMethod]
    public async Task UnavailableOriginalDoesNotBlockBackfillOrDownloadsForANewlySelectedChat()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive.Metadata;
        var store = fixture.Archive.BinaryStore;
        var existing = archive.TryClaimTelegramHistory(fixture.Authority)!;
        Assert.IsTrue(archive.TryCommitTelegramHistory(existing, new(existing.Request, 0, 0, [])));
        fixture.Enqueue(512);

        var peer = new TelegramPeer(TelegramPeerKind.Group, 112);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(fixture.Authority, [new(peer, "New synthetic chat")]));
        var catalog = archive.ReadTelegramCatalog(fixture.Authority.Scope, 0, "New synthetic chat");
        var chat = catalog.Chats.Single();
        Assert.IsNotNull(archive.TrySetTelegramSelection(fixture.Authority.Scope, catalog.Revisions.Desired, [new(chat.Id, true)]));
        var authority = fixture.Authority;
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var reader = PrincipalFixture.Local(authority.Scope.WorkspaceId);
        var source = new BlockingOriginalClient((request, _) => request.SourceId == 777
            ? Task.FromException<TelegramOriginalChunk>(new TelegramOriginalUnavailableException())
            : Task.FromResult(new TelegramOriginalChunk(new byte[512], true, [1])));
        var downloader = new ArchiveMediaDownloader(archive, store);
        Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));

        var history = archive.TryClaimTelegramHistory(authority)!;
        Assert.AreEqual(peer, history.Request.Peer);
        var file = new CapturedMedia(CapturedMediaKind.Document, 801, "application/octet-stream", "synthetic.bin", 512, [1]);
        var message = new MessageObservation(peer, 9, null, [2], new PresentMessage("Newly selected chat", [file]));
        Assert.IsTrue(archive.TryCommitTelegramHistory(history, new(history.Request, 9, 9, [message])));
        var final = archive.TryClaimTelegramHistory(authority)!;
        Assert.IsTrue(archive.TryCommitTelegramHistory(final, new(final.Request, 0, 9, [])));
        for (int turn = 0; turn < 4; turn++)
            Assert.IsTrue(await downloader.DownloadAsync(runtime, authority, source));
        Assert.IsFalse(await downloader.DownloadAsync(runtime, authority, source));

        var jobs = archive.ReadArchiveJobs(1, null, 0).Where(job => job.Kind == ArchiveJobKind.Media).ToArray();
        Assert.HasCount(2, jobs);
        Assert.HasCount(1, jobs.Where(job => job.Status == ArchiveJobStatus.Complete).ToArray());
        Assert.AreEqual(ArchiveJobCondition.SourceRevisionUnavailable, jobs.Single(job => job.Status == ArchiveJobStatus.SourceUnavailable).Condition);
        CollectionAssert.AreEqual(new long[] { 777, 801 }, source.Requests.ToArray());
        var detail = new ReaderOperations(archive, store, "synthetic", "").MessageInformation(reader, authority.Scope, new(chat.Id, 9));
        Assert.AreEqual(ReaderMediaAvailability.Available, detail.Media.Single().State);
    }

    [TestMethod]
    public async Task ProcessingRetainsOneSearchableTranscriptAndAVerifiedCopyWhileLiveCaptureAndDownloadsContinue()
    {
        using var fixture = new Fixture();
        byte[] bytes = new byte[8_192];
        fixture.EnqueueAudio(bytes.Length);
        var archive = fixture.Archive.Metadata;
        var store = fixture.Archive.BinaryStore;
        var authority = fixture.Authority;
        var principal = PrincipalFixture.Local(1);
        var download = new ArchiveMediaDownloader(archive, store);

        async Task Publish(byte[] contents)
        {
            var source = new BlockingOriginalClient((_, _) => Task.FromResult(new TelegramOriginalChunk(contents, true, [1])));
            for (int turn = 0; turn < 4; turn++)
                Assert.IsTrue(await download.DownloadAsync(AccessAdmission.ResolveRuntime(authority), authority, source)
                    .WaitAsync(TimeSpan.FromSeconds(5)));
        }

        await Publish(bytes);
        var recording = new MediaRevisionId(archive.ReadArchiveJobs(1, null, 0)
            .Single(job => job.Kind == ArchiveJobKind.Media).Original!.Id);
        var chat = archive.ReadTelegramCatalog(authority.Scope, 0, "").Chats.Single().Id;

        var processing = new MediaProcessingService(archive, store, TimeProvider.System);
        var reader = new ReaderOperations(archive, store, "synthetic", "", mediaProcessing: processing);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transcript = new TranscriptResult(TranscriptState.Available, "Synthetic transcription", "seashell lighthouse", "en");
        var delivery = Guid.NewGuid();
        var pending = processing.TranscribeAsync(principal, authority, recording, delivery, null, async (input, token) =>
        {
            Assert.IsTrue(input.Span.SequenceEqual(bytes));
            entered.TrySetResult();
            await finish.Task.WaitAsync(token);
            return transcript;
        }, CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(MediaProcessingState.Processing,
                reader.Dashboard(principal, 1).Accounts.Single().Processing?.State);
            Assert.AreEqual(0, archive.SearchReader(authority.Scope, new("seashell", null, null)).Transcripts?.Count ?? 0);
            fixture.EnqueueAudio(bytes.Length, message: 2);
            await Publish(bytes);
            Assert.AreEqual(2, archive.ReadDownloadWork(1)[authority.Scope.AccountId].Verified);
        }
        finally { finish.TrySetResult(); }

        Assert.AreEqual(MediaProcessingState.Complete, await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(MediaProcessingState.Complete, await processing.TranscribeAsync(principal, authority, recording,
            delivery, null, (_, _) => Task.FromResult(transcript), CancellationToken.None));
        var hit = reader.Search(principal, authority.Scope, new("seashell", chat, null)).Transcripts!.Single();
        Assert.AreEqual(recording.Value, hit.Recording);
        Assert.AreEqual("Synthetic transcription", hit.Source);
        Assert.AreEqual(1, reader.Transcript(principal, authority.Scope, new(chat, 1), recording, null).Revisions.Count);

        var compression = Guid.NewGuid();
        Assert.AreEqual(MediaProcessingState.Complete, await processing.CompressAsync(principal, authority, recording, compression, CancellationToken.None));
        Assert.AreEqual(MediaProcessingState.Complete, await processing.CompressAsync(principal, authority, recording, compression, CancellationToken.None));
        Assert.AreEqual(MediaProcessingState.Superseded, await processing.CompressAsync(principal, authority, recording, Guid.NewGuid(), CancellationToken.None));
        var derivative = reader.MessageInformation(principal, authority.Scope, new(chat, 1)).CompressedCopies!.Single();
        Assert.AreEqual(bytes.LongLength, derivative.InputBytes);
        Assert.IsTrue(derivative.OutputBytes > 0 && derivative.SavedBytes > 0);
        await using var compressed = new MemoryStream(reader.CompressedCopy(principal, authority.Scope, new(chat, 1), recording, CancellationToken.None));
        await using var decoder = new GZipStream(compressed, CompressionMode.Decompress);
        using var restored = new MemoryStream();
        await decoder.CopyToAsync(restored);
        CollectionAssert.AreEqual(bytes, restored.ToArray());

        var namedReader = archive.CreateLocalReader(1, 1, "Synthetic limited reader", "synthetic digest",
            [new(authority.Scope.AccountId, chat)]);
        var access = new OwnerBrowserAccess(1, TimeProvider.System, archive.ReadWorkspaceAccess);
        var restricted = access.ResolvePrincipal(access.IssueGrant(namedReader.Id, namedReader.Revision));
        Assert.IsFalse(reader.MessageInformation(restricted, authority.Scope, new(chat, 1)).CanSaveCompressedCopy);
        Assert.ThrowsExactly<KeyNotFoundException>(() =>
            reader.CompressedCopy(restricted, authority.Scope, new(chat, 1), recording, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() =>
            processing.CompressAsync(restricted, authority, recording, compression, CancellationToken.None));

        byte[] tiny = [1, 2, 3, 4];
        fixture.EnqueueAudio(tiny.Length, message: 3);
        await Publish(tiny);
        var smallRevision = new MediaRevisionId(reader.MessageInformation(principal, authority.Scope, new(chat, 3)).Media.Single().Id);
        Assert.AreEqual(MediaProcessingState.NoSavings, await processing.CompressAsync(principal, authority, smallRevision, Guid.NewGuid(),
            CancellationToken.None));
        Assert.AreEqual(MediaProcessingState.NoSavings, reader.Dashboard(principal, 1).Accounts.Single().Processing?.State);
        Assert.AreEqual(0, reader.MessageInformation(principal, authority.Scope, new(chat, 3)).CompressedCopies!.Count);
        Assert.IsNotNull(archive.FindAvailableOriginal(authority.Scope, smallRevision));

        fixture.Restart();
        archive = fixture.Archive.Metadata;
        Assert.IsNotNull(archive.FindAvailableOriginal(authority.Scope, recording));
        Assert.AreEqual(derivative, archive.ReadMessageInformation(authority.Scope, new(chat, 1)).CompressedCopies!.Single());
    }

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
        var downloadService = new DownloadService(archive, clock, downloads);
        var downloader = new ArchiveMediaDownloader(archive, store, downloadService: downloadService);
        var downloadAuthority = fixture.Authority;
        Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(fixture.Authority), fixture.Authority, source));
        Assert.AreEqual((initial.Length / 30L, (DateTimeOffset?)clock.GetUtcNow()), downloads.Read(downloadAuthority));
        Assert.AreEqual((0L, (DateTimeOffset?)null), downloads.Read(downloadAuthority with { Scope = new AccountArchive(1, 999) }));
        var reader = new ReaderOperations(archive, store, "synthetic", "", clock, downloadService: downloadService);
        DashboardMediaWork ReadMedia()
        {
            downloadService.Refresh();
            return reader.Dashboard(PrincipalFixture.Local(1), 1).Accounts.Single().Media!;
        }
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
        var originals = new OriginalOperations(archive, store);
        var grant = PrincipalFixture.Local(1);
        Assert.IsNull(originals.Locate(grant, new AccountArchive(1, 999), publishing.Claim.Revision));
        Assert.AreEqual(ArchiveJobStatus.Complete, archive.ReadArchiveJobs(1, null, 0).Single(item => item.Id == job.Id).Status);
        var original = originals.Locate(grant, publishing.Claim.Scope, publishing.Claim.Revision);
        Assert.IsNotNull(original);
        var unavailable = Assert.ThrowsExactly<OriginalIntegrityException>(() => originals.Open(grant, original));
        Assert.AreEqual(ArchiveJobCondition.OriginalMissing, unavailable.Fault);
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
        DashboardMediaActivity ReadActivity() => archive.ReadDownloadWork(1)[fixture.Authority.Scope.AccountId].Activity!;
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

    private sealed class AccessAwareOriginalSource(TelegramPeer peer) : ITelegramOriginalSource, ITelegramChatAccessSource
    {
        public TelegramChatReadAccess Access { get; set; } = TelegramChatReadAccess.Readable;
        public TelegramChatReadAccess? Latest { get; set; }
        public bool DenyDuringTransfer { get; set; }
        public (TelegramChatReadAccess Evidence, Exception Error)? StaleFailure { get; set; }
        public List<long> Offsets { get; } = [];

        public TelegramChatReadAccess KnownChatReadAccess(TelegramPeer requestedPeer) =>
            requestedPeer == peer ? Access : TelegramChatReadAccess.Unknown;

        public T UseLatestChatReadAccess<T>(TelegramPeer requestedPeer, Func<TelegramChatReadAccess, T> use) =>
            use(requestedPeer == peer ? Latest ?? Access : TelegramChatReadAccess.Unknown);

        public Task<TelegramChatReadAccess> RefreshChatReadAccessAsync(TelegramPeer requestedPeer, ImmutableArray<byte> _) =>
            Task.FromResult(KnownChatReadAccess(requestedPeer));

        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Offsets.Add(offset);
            if (StaleFailure is { } stale)
            {
                StaleFailure = null;
                Access = stale.Evidence;
                throw stale.Error;
            }
            if (DenyDuringTransfer)
            {
                DenyDuringTransfer = false;
                Access = TelegramChatReadAccess.Denied;
                throw new TelegramOriginalChatAccessDeniedException();
            }
            if (request.SourceId == 778)
                throw new TelegramOriginalUnavailableException();
            bool firstChunk = request.SourceId == 777 && offset == 0;
            return Task.FromResult(new TelegramOriginalChunk(new byte[firstChunk ? MediaChunk.MaximumLength : 512], !firstChunk, [1]));
        }
    }

    private sealed class ScopedProbeSource(TelegramPeer readable, Task<TelegramChatReadAccess> pending)
        : ITelegramOriginalSource, ITelegramChatAccessSource
    {
        internal List<TelegramPeer> Transfers { get; } = [];
        internal int Probes { get; private set; }

        public TelegramChatReadAccess KnownChatReadAccess(TelegramPeer peer) => peer == readable
            ? TelegramChatReadAccess.Readable : TelegramChatReadAccess.Unknown;

        public Task<TelegramChatReadAccess> RefreshChatReadAccessAsync(TelegramPeer peer, ImmutableArray<byte> _)
        {
            Probes++;
            return peer == readable ? Task.FromResult(TelegramChatReadAccess.Readable) : pending;
        }

        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Transfers.Add(request.Peer);
            return Task.FromResult(new TelegramOriginalChunk(new byte[512], true, [1]));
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

        internal void EnqueueAudio(long length, int message = 1)
        {
            var item = new CapturedMedia(CapturedMediaKind.Document, 900 + message, "audio/wav", "synthetic.wav", length,
                ImmutableArray.Create<byte>(1), DisplayKind: ArchivedMediaKind.Audio);
            var observed = new MessageObservation(_peer, message, new SourceTransition(0, checked((int)(10 + message))),
                [9], new PresentMessage("Synthetic audio", [item]));
            var receipt = Archive.Metadata.ReadLiveResume(Authority.Scope).Receipt;
            Assert.AreEqual(CaptureCommit.Committed, Archive.Metadata.CommitLive(new LiveCaptureBatch(Authority, receipt, Guid.NewGuid(), null, [observed])));
        }

        internal void EditAttachment(long sourceId, int position)
        {
            var file = new CapturedMedia(CapturedMediaKind.Document, sourceId, "application/octet-stream", "synthetic.bin", 512, [1]);
            var observation = new MessageObservation(_peer, 1, new SourceTransition(0, position), [(byte)position],
                new PresentMessage("Edited synthetic caption", [file]));
            var receipt = Archive.Metadata.ReadLiveResume(Authority.Scope).Receipt;
            Assert.AreEqual(CaptureCommit.Committed,
                Archive.Metadata.CommitLive(new LiveCaptureBatch(Authority, receipt, Guid.NewGuid(), null, [observation])));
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
