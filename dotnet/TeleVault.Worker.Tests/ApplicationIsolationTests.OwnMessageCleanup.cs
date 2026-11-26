using System.Collections.Immutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task OwnMessageCleanupPausesCaptureAndRestoresPriorStateAfterVerifiedOrPartlyUnknownRemoval(
        bool wasPaused, bool unknown)
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var principal = PrincipalFixture.Local(scope.WorkspaceId);
        var (store, revision, originalBytes) = fixture.CaptureOfflineExportFixture();
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        long sent = clock.GetUtcNow().ToUnixTimeSeconds() - 1;
        var provider = new CleanupProvider(sent, unknown, () => archive.ReadTelegramLivePlan(scope) is null);
        var accounts = new TelegramAccounts(archive, (_, _) => provider);
        var operations = new OwnMessagePreviewOperations(archive, store, accounts, clock);
        var stopped = CancellationToken.None;
        try
        {
            if (wasPaused)
                await accounts.ControlAsync(principal, scope, TelegramAccountControl.Pause);
            Assert.AreEqual(wasPaused, archive.ReadTelegramLivePlan(scope) is null);

            var result = await operations.PreviewAsync(principal, scope, chat,
                new OwnMessagePreviewSelection.All(), stopped, cleanup: true);
            var preview = Assert.IsInstanceOfType<OwnMessagePreviewResponse.Read>(result);
            Assert.IsTrue(provider.PausedWhenDiscoveryBegan);
            Assert.IsNull(archive.ReadTelegramLivePlan(scope));
            Guid run = preview.Cleanup ?? throw new AssertFailedException("Expected a confirmation.");
            Assert.AreEqual(OwnMessageBackupStatus.Missing, preview.Messages.Single(row => row.Id == 22).Backup);
            Assert.ThrowsExactly<ArgumentException>(() => accounts.ConfirmCleanup(principal, scope, chat, run, new(false)));
            Assert.ThrowsExactly<KeyNotFoundException>(() => accounts.ConfirmCleanup(principal, scope, chat + 1, run, new(true)));
            Assert.AreEqual(0, provider.Sent.Count);

            var starting = accounts.ConfirmCleanup(principal, scope, chat, run, new(true));
            Assert.AreEqual(OwnMessageCleanupPhase.Removing, starting.Phase);
            Assert.AreEqual(4, starting.Total);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsNull(archive.ReadTelegramLivePlan(scope));
            CollectionAssert.AreEqual(new[] { 17, 19, 22 }, provider.Sent.ToArray());
            provider.Release.SetResult();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            OwnMessageCleanupStatus status;
            do
            {
                await Task.Delay(25, deadline.Token);
                status = accounts.CleanupStatus(principal, scope, chat, run)!;
            } while (status.Phase == OwnMessageCleanupPhase.Removing);

            Assert.AreEqual(unknown ? OwnMessageCleanupPhase.Stopped : OwnMessageCleanupPhase.Completed, status.Phase);
            Assert.AreEqual(unknown ? 2 : 3, status.Removed);
            Assert.AreEqual(unknown ? 1 : 0, status.Unverified);
            Assert.AreEqual(1, status.Skipped);
            Assert.AreEqual(wasPaused, archive.ReadTelegramLivePlan(scope) is null);
            CollectionAssert.AreEqual(new[] { 17, 19, 22 }, provider.Checked.Last().ToArray());
            Assert.AreEqual(status, accounts.ConfirmCleanup(principal, scope, chat, run, new(true)));

            var anchor = new ReaderAnchor(chat, 19);
            Assert.IsNotEmpty(archive.ReadReaderHistory(scope, anchor, null).Revisions);
            var originals = fixture.MapOriginals(store);
            var retained = originals.Locate(principal, scope, revision, anchor);
            Assert.IsNotNull(retained);
            using var opened = originals.Open(principal, retained);
            var copy = new byte[originalBytes.Length];
            opened.ReadBlock(principal, 0, copy);
            CollectionAssert.AreEqual(originalBytes, copy);
        }
        finally
        {
            provider.Release.TrySetResult();
            await accounts.StopAsync(stopped);
        }
    }

    [TestMethod]
    public async Task BasicGroupOwnMessageCleanupStopsBeforeSendingIfMembershipChangesAfterDiscovery()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var principal = PrincipalFixture.Local(scope.WorkspaceId);
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var provider = new CleanupProvider(clock.GetUtcNow().ToUnixTimeSeconds() - 1, false,
            () => archive.ReadTelegramLivePlan(scope) is null);
        var accounts = new TelegramAccounts(archive, (_, _) => provider);
        try
        {
            var operations = new OwnMessagePreviewOperations(archive, null!, accounts, clock);
            var preview = Assert.IsInstanceOfType<OwnMessagePreviewResponse.Read>(await operations.PreviewAsync(principal, scope,
                chat, new OwnMessagePreviewSelection.All(), CancellationToken.None, cleanup: true));
            Guid run = preview.Cleanup!.Value;
            provider.Member = false;
            accounts.ConfirmCleanup(principal, scope, chat, run, new(true));

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            OwnMessageCleanupStatus status;
            do
            {
                await Task.Delay(25, deadline.Token);
                status = accounts.CleanupStatus(principal, scope, chat, run)!;
            } while (status.Phase == OwnMessageCleanupPhase.Removing);

            Assert.AreEqual(OwnMessageCleanupPhase.Stopped, status.Phase);
            Assert.AreEqual(OwnMessageCleanupIssue.AccessChanged, status.Issue);
            Assert.IsEmpty(provider.Sent);
            Assert.IsNotNull(archive.ReadTelegramLivePlan(scope));
            Assert.AreEqual("pebble from A", archive.ReadReaderHistory(scope, new(chat, Message), null).Revisions.Single().Text);
        }
        finally
        {
            provider.Release.TrySetResult();
            await accounts.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task InterruptedOwnMessageCleanupRestoresCaptureAndRechecksOnlySubmittedIdsOnRestart()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(scope.WorkspaceId);
        var chat = fixture.FirstChat;
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var provider = new CleanupProvider(clock.GetUtcNow().ToUnixTimeSeconds() - 1, false,
            () => archive.ReadTelegramLivePlan(scope) is null);
        var accounts = new TelegramAccounts(archive, (_, _) => provider);
        var operations = new OwnMessagePreviewOperations(archive, null!, accounts, clock);
        var stopped = CancellationToken.None;
        Guid run;
        try
        {
            var preview = Assert.IsInstanceOfType<OwnMessagePreviewResponse.Read>(
                await operations.PreviewAsync(principal, scope, chat, new OwnMessagePreviewSelection.All(), stopped, cleanup: true));
            run = preview.Cleanup!.Value;
            accounts.ConfirmCleanup(principal, scope, chat, run, new(true));
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await accounts.StopAsync(stopped);
        }
        var interrupted = accounts.CleanupStatus(principal, scope, chat, run)!;
        Assert.AreEqual(OwnMessageCleanupPhase.Stopped, interrupted.Phase);
        Assert.AreEqual(3, interrupted.Unverified);
        Assert.IsNotNull(archive.ReadTelegramLivePlan(scope));

        var restarted = new TelegramAccounts(archive, (owner, _) => owner.Account == scope ? provider :
            new CleanupProvider(clock.GetUtcNow().ToUnixTimeSeconds() - 1, false, () => false) { ConnectedUser = 102 });
        try
        {
            await restarted.StartAsync(stopped);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            OwnMessageCleanupStatus recovered;
            do
            {
                await Task.Delay(25, deadline.Token);
                recovered = restarted.CleanupStatus(principal, scope, chat, run)!;
            } while (recovered.Unverified != 0);

            Assert.AreEqual(OwnMessageCleanupPhase.Completed, recovered.Phase);
            Assert.AreEqual(3, recovered.Removed);
            CollectionAssert.AreEqual(new[] { 17, 19, 22 }, provider.Checked.Last().ToArray());
            CollectionAssert.AreEqual(new[] { 17, 19, 22 }, provider.Sent.ToArray());
            Assert.IsNotNull(archive.ReadTelegramLivePlan(scope));
        }
        finally
        {
            await restarted.StopAsync(stopped);
        }
    }

    private sealed class CleanupProvider(long time, bool unknown, Func<bool> capturePaused)
        : ITelegramAccountClient, IOwnMessagePreviewSource, IOwnMessageCleanupSource
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<int> Sent = [];
        public readonly List<IReadOnlyList<int>> Checked = [];
        public bool PausedWhenDiscoveryBegan { get; private set; }
        public long ConnectedUser { get; init; } = 101;
        public bool Member { get; set; } = true;

        public Task<OwnMessageSourcePreview> PreviewOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
            ImmutableArray<byte> protectedPeers, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
        {
            PausedWhenDiscoveryBegan = capturePaused();
            return Task.FromResult<OwnMessageSourcePreview>(new OwnMessageSourcePreview.Read(
            [
                new(17, time, "Synthetic text", false, [1], []),
                new(19, time, "Synthetic media", true, [3], [0]),
                new(20, time, "Synthetic message which will fail ownership recheck", false, [4], []),
                new(22, time, "Synthetic missing copy", false, [22], []),
            ], OwnMessageCoverage.AccessibleHistory));
        }

        public Task<OwnMessageBatchRead> InspectOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
            IReadOnlyList<int> ids, ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
        {
            Assert.AreEqual(new TelegramPeer(TelegramPeerKind.Group, 99), peer);
            Assert.AreEqual(101L, user);
            Checked.Add(ids);
            var messages = ids.ToDictionary(id => id, id => id switch
            {
                20 => OwnMessagePresence.OtherMessage,
                22 when unknown && Sent.Count != 0 => OwnMessagePresence.Unknown,
                _ => Sent.Contains(id) ? OwnMessagePresence.Absent : OwnMessagePresence.Eligible,
            });
            messages.Add(777, OwnMessagePresence.Eligible);
            return Task.FromResult(new OwnMessageBatchRead(Member, messages));
        }

        public async Task<OwnMessageBatchSend> RemoveOwnMessagesAsync(TelegramPeer peer, IReadOnlyList<int> ids,
            ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
        {
            Assert.AreEqual(new TelegramPeer(TelegramPeerKind.Group, 99), peer);
            Sent.AddRange(ids);
            Started.SetResult();
            await Release.Task.WaitAsync(cancellation);
            return new(OwnMessageCleanupIssue.Unverified);
        }

        public Task<TelegramLoginReply> SendCodeAsync(string phone) => throw new AssertFailedException();
        public Task<TelegramLoginReply> ResendCodeAsync() => throw new AssertFailedException();
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => throw new AssertFailedException();
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => throw new AssertFailedException();
        public Task<TelegramLoginReply> VerifyAsync() => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Authorized(ConnectedUser));
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => throw new AssertFailedException();
        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish) =>
            throw new AssertFailedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
