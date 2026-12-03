using TeleVault.Application;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Data.Sqlite;
using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using static TeleVault.Worker.Telegram.TelegramLoginReply;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class TelegramAccountsTests
{
    [TestMethod]
    public async Task CancelFencesLateAuthorizationAndRetriesRemoteRevocation()
    {
        using var fixture = new Fixture();
        var first = fixture.Archive.CreateTelegramAccount(1, "First synthetic account");
        var second = fixture.Archive.CreateTelegramAccount(1, "Second synthetic account");
        var late = new TaskCompletionSource<TelegramLoginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var submitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompt = new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, null, null);
        var client = new SyntheticClient(new Code(prompt))
        {
            SubmitCode = () => { submitted.SetResult(); return late.Task; },
            Revocations = new Queue<TelegramLoginReply>([new Failed(TelegramLoginProblem.RevocationUnconfirmed), new Revoked()]),
        };
        var owner = new TelegramAccounts(fixture.Archive, (binding, _) => binding.Account == first.Scope
            ? client : new SyntheticClient(new Authorized(200)));
        try
        {
            await owner.BeginAsync(PrincipalFixture.Local(second.Scope.WorkspaceId), second.Scope, "+15550100002");
            var waiting = await owner.BeginAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, "+15550100001");
            Guid attempt = waiting.Authorization.Attempt!.Value;
            var signIn = owner.AdvanceAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, attempt, new TelegramLoginAction.Code("12345"));
            await submitted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var cancel = owner.AdvanceAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, attempt, new TelegramLoginAction.Cancel());
            Assert.IsInstanceOfType<TelegramAccountPhase.Revoking>(fixture.Archive.ReadTelegramAccount(first.Scope)?.Authorization.Phase);
            Assert.ThrowsExactly<KeyNotFoundException>(() => owner.AdvanceAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, attempt, new TelegramLoginAction.Cancel()));

            late.SetResult(new Authorized(100));
            Assert.IsInstanceOfType<TelegramAccountPhase.Revoking>((await signIn).Authorization.Phase);
            var stillRevoking = (TelegramAccountPhase.Revoking)(await cancel).Authorization.Phase;
            Assert.AreEqual(TelegramLoginProblem.RevocationUnconfirmed, stillRevoking.Problem?.Kind);
            Assert.IsNull(fixture.Archive.ReadTelegramAccount(first.Scope)?.Authorization.TelegramUser);
            Assert.AreEqual(200L, fixture.Archive.ReadTelegramAccount(second.Scope)?.Authorization.TelegramUser);

            var disconnected = await owner.ControlAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, TelegramAccountControl.RetryRevocation);
            Assert.IsInstanceOfType<TelegramAccountPhase.Disconnected>(disconnected.Authorization.Phase);
            Assert.HasCount(2, client.RevocationRequests);
            CollectionAssert.AreEquivalent(new[] { false, false }, client.RevocationRequests);
            Assert.IsTrue(client.Disposed);
        }
        finally
        {
            late.TrySetResult(new Failed(TelegramLoginProblem.OutcomeUnknown));
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task DisconnectPreservesRetainedHistoryWhileTheOtherAccountKeepsCapturing()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var first = archive.CreateTelegramAccount(1, "Synthetic first archive");
        var second = archive.CreateTelegramAccount(1, "Synthetic second archive");
        var principal = PrincipalFixture.Local(first.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 78);
        var firstClient = new SyntheticClient(new Authorized(123))
        {
            Revocations = new Queue<TelegramLoginReply>([new Failed(TelegramLoginProblem.RevocationUnconfirmed), new Revoked()]),
        };
        var secondClient = new SyntheticClient(new Authorized(124));
        var owner = new TelegramAccounts(archive, (binding, _) => binding.Account == first.Scope ? firstClient : secondClient);
        try
        {
            await owner.BeginAsync(principal, first.Scope, "+15550100001");
            await owner.BeginAsync(principal, second.Scope, "+15550100002");
            var (firstAuthority, firstAnchor) = SelectSharedPeer(first.Scope);
            var (secondAuthority, secondAnchor) = SelectSharedPeer(second.Scope);
            Commit(firstAuthority, 0, 8, new PresentMessage("First account history", []));
            Commit(firstAuthority, 1, 9, new DeletedMessage());
            Commit(secondAuthority, 0, 8, new PresentMessage("Second account history", []));

            var pending = await owner.ControlAsync(principal, first.Scope, TelegramAccountControl.Disconnect);
            var revocation = (TelegramAccountPhase.Revoking)pending.Authorization.Phase;
            Assert.AreEqual(TelegramLoginProblem.RevocationUnconfirmed, revocation.Problem?.Kind);
            Assert.IsNull(archive.ReadTelegramLivePlan(first.Scope));
            Assert.AreEqual(CaptureCommit.Fenced, archive.CommitLive(new(firstAuthority, 2, Guid.NewGuid(), null,
                [new MessageObservation(peer, 7, new SourceTransition(0, 10), [10], new PresentMessage("Late first-account update", []))])));
            AssertRetainedHistory(firstAnchor);

            var disconnected = await owner.ControlAsync(principal, first.Scope, TelegramAccountControl.RetryRevocation);
            Assert.IsInstanceOfType<TelegramAccountPhase.Disconnected>(disconnected.Authorization.Phase);
            AssertRetainedHistory(firstAnchor);
            Assert.IsTrue(firstClient.Disposed);
            Assert.IsFalse(secondClient.Disposed);
            Assert.IsEmpty(secondClient.RevocationRequests);
            Assert.AreEqual(secondAuthority, archive.ReadTelegramLivePlan(second.Scope)?.Authority);
            Assert.AreEqual("Second account history", archive.ReadReaderHistory(second.Scope, secondAnchor, null).Revisions.Single().Text);
            Commit(secondAuthority, 1, 9, new PresentMessage("Second account still capturing", []));
            Assert.AreEqual("Second account still capturing", archive.ReadReaderTimeline(second.Scope, secondAnchor.Chat,
                new(ReaderTimelinePage.Latest)).Rows.Single().Text);
        }
        finally
        {
            await owner.StopAsync(CancellationToken.None);
        }

        (LiveCaptureAuthority, ReaderAnchor) SelectSharedPeer(AccountArchive scope)
        {
            var authority = archive.ReadTelegramLivePlan(scope)!.Authority;
            Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new(peer, "Shared synthetic source")]));
            var chat = archive.ReadTelegramCatalog(scope, 0, "").Chats.Single();
            Assert.IsNotNull(archive.TrySetTelegramSelection(scope, 0, [new TelegramSelectionEdit(chat.Id, true)]));
            return (archive.ReadTelegramLivePlan(scope)!.Authority, new(chat.Id, 7));
        }

        void Commit(LiveCaptureAuthority authority, long previous, int pts, CapturedMessageState state) =>
            Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(new(authority, previous, Guid.NewGuid(), null,
                [new MessageObservation(peer, 7, new SourceTransition(0, pts), [(byte)pts], state)])));

        void AssertRetainedHistory(ReaderAnchor anchor)
        {
            var history = archive.ReadReaderHistory(first.Scope, anchor, after: null);
            Assert.HasCount(2, history.Revisions);
            Assert.AreEqual("First account history", history.Revisions[0].Text);
            Assert.IsTrue(history.Revisions[1].Deleted);
        }
    }

    [TestMethod]
    public async Task ChallengeFailuresCanBeRetriedAndPauseSurvivesVerifiedRestart()
    {
        using var fixture = new Fixture();
        var account = fixture.Archive.CreateTelegramAccount(1, "Synthetic account");
        var prompt = new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms, DateTimeOffset.UnixEpoch);
        var replies = new Queue<TelegramLoginReply>([new Failed(TelegramLoginProblem.InvalidCode), new Password()]);
        var passwords = new Queue<TelegramLoginReply>([new Failed(TelegramLoginProblem.WrongPassword), new Authorized(101)]);
        var owner = new TelegramAccounts(fixture.Archive, (_, existing) =>
        {
            Assert.IsFalse(existing);
            return new SyntheticClient(new Code(prompt))
            {
                SubmitCode = () => Task.FromResult(replies.Dequeue()),
                SubmitPassword = () => Task.FromResult(passwords.Dequeue()),
            };
        });
        try
        {
            var waiting = await owner.BeginAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, "+15550100001");
            Guid attempt = waiting.Authorization.Attempt!.Value;
            Assert.ThrowsExactly<ArgumentException>(() => owner.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, attempt, new TelegramLoginAction.Code("no")));
            var failed = await owner.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, attempt, new TelegramLoginAction.Code("12345"));
            Assert.AreEqual(TelegramLoginProblem.InvalidCode, ((TelegramAccountPhase.Code)failed.Authorization.Phase).Problem?.Kind);
            await owner.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, attempt, new TelegramLoginAction.Resend());
            var password = await owner.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, attempt, new TelegramLoginAction.Code("12345"));
            Assert.IsInstanceOfType<TelegramAccountPhase.Password>(password.Authorization.Phase);
            var wrong = await owner.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, attempt, new TelegramLoginAction.Password("synthetic wrong"));
            Assert.AreEqual(TelegramLoginProblem.WrongPassword, ((TelegramAccountPhase.Password)wrong.Authorization.Phase).Problem?.Kind);
            await owner.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, attempt, new TelegramLoginAction.Password("synthetic correct"));
            await owner.ControlAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, TelegramAccountControl.Pause);
        }
        finally
        {
            await owner.StopAsync(CancellationToken.None);
        }

        var verified = new TaskCompletionSource<TelegramLoginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var restored = new TelegramAccounts(fixture.Archive, (binding, existing) =>
        {
            Assert.AreEqual(account.Scope, binding.Account);
            Assert.IsTrue(existing);
            return new SyntheticClient(new Authorized(101)) { Verify = () => verified.Task };
        });
        await restored.StartAsync(CancellationToken.None);
        Assert.IsInstanceOfType<TelegramAccountPhase.Checking>(fixture.Archive.ReadTelegramAccount(account.Scope)?.Authorization.Phase);
        verified.SetResult(new Authorized(101));
        await restored.StopAsync(CancellationToken.None);
        Assert.AreEqual(new TelegramAccountPhase.Connected(true), fixture.Archive.ReadTelegramAccount(account.Scope)?.Authorization.Phase);
    }

    [TestMethod]
    public async Task AReopenedChallengeKeepsItsAttemptAndMountsTheExistingSession()
    {
        using var fixture = new Fixture();
        var account = fixture.Archive.CreateTelegramAccount(1, "Synthetic account");
        var first = new TelegramAccounts(fixture.Archive, (_, _) => new SyntheticClient(new Code(
            new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 6, null, null))));
        var waiting = await first.BeginAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, "+15550100001");
        await first.StopAsync(CancellationToken.None);

        var second = new TelegramAccounts(fixture.Archive, (binding, existing) =>
        {
            Assert.IsTrue(existing);
            Assert.AreEqual(waiting.Authorization.Generation, binding.Generation);
            return new SyntheticClient(new Authorized(101));
        });
        try
        {
            await second.StartAsync(CancellationToken.None);
            Assert.AreEqual(waiting, fixture.Archive.ReadTelegramAccount(account.Scope));
            var signedIn = await second.AdvanceAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, waiting.Authorization.Attempt!.Value,
                new TelegramLoginAction.Code("123456"));
            Assert.AreEqual(new TelegramAccountPhase.Connected(false), signedIn.Authorization.Phase);
            Assert.AreEqual(101L, signedIn.Authorization.TelegramUser);
        }
        finally
        {
            await second.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task DiscoveryAndReselectionStayScopedAndFenceAnInFlightPage()
    {
        using var fixture = new Fixture();
        var first = fixture.Archive.CreateTelegramAccount(1, "First synthetic account");
        var second = fixture.Archive.CreateTelegramAccount(1, "Second synthetic account");
        var peer = new TelegramPeer(TelegramPeerKind.Channel, 1001);
        var pageStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completePage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstPages = 0;
        var owner = new TelegramAccounts(fixture.Archive, (binding, _) => new SyntheticClient(new Authorized(binding.Account.AccountId + 100))
        {
            Discover = async publish =>
            {
                if (binding.Account == first.Scope && ++firstPages == 2)
                {
                    pageStarted.SetResult();
                    await completePage.Task;
                }
                if (!publish([new DiscoveredTelegramChat(peer, "Synthetic discussion")]))
                    throw new TelegramAccountConflictException();
                return false;
            },
        });
        try
        {
            await owner.BeginAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, "+15550100001");
            await owner.BeginAsync(PrincipalFixture.Local(second.Scope.WorkspaceId), second.Scope, "+15550100002");
            Assert.IsFalse(await owner.DiscoverAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, restart: true));
            Assert.IsFalse(await owner.DiscoverAsync(PrincipalFixture.Local(second.Scope.WorkspaceId), second.Scope, restart: true));
            var firstChat = fixture.Archive.ReadTelegramCatalog(first.Scope, 0, "DISCUSSION").Chats.Single();
            var secondChat = fixture.Archive.ReadTelegramCatalog(second.Scope, 0, "").Chats.Single();
            Assert.AreEqual(firstChat, secondChat);
            Assert.IsFalse(firstChat.Selected);
            Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM SourceCheckpoint"));

            var select = new TelegramSelectionEdit(firstChat.Id, true);
            Assert.AreEqual(new TelegramPolicyRevisions(1, 0), fixture.Archive.TrySetTelegramSelection(first.Scope, 0, [select]));
            Assert.IsNull(fixture.Archive.TrySetTelegramSelection(first.Scope, 0, [select with { Selected = false }]));
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE AccountId = 1 AND kind = 4"));
            Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE AccountId = 2"));

            var page = owner.DiscoverAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, restart: false);
            await pageStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await owner.ControlAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, TelegramAccountControl.Pause);
            completePage.SetResult();
            await Assert.ThrowsExactlyAsync<TelegramAccountConflictException>(async () => await page);
            await owner.ControlAsync(PrincipalFixture.Local(first.Scope.WorkspaceId), first.Scope, TelegramAccountControl.Resume);
            fixture.Archive.TrySetTelegramSelection(first.Scope, 1, [select with { Selected = false }]);
            Assert.AreEqual(new TelegramPolicyRevisions(3, 0), fixture.Archive.TrySetTelegramSelection(first.Scope, 2, [select]));
            Assert.IsTrue(fixture.Archive.ReadTelegramCatalog(first.Scope, 0, "").Chats.Single().Selected);
            Assert.IsFalse(fixture.Archive.ReadTelegramCatalog(second.Scope, 0, "").Chats.Single().Selected);
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE AccountId = 1 AND kind = 2"));
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE AccountId = 1 AND kind = 4"));
        }
        finally
        {
            completePage.TrySetResult();
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task ManualChatDiscoveryWorksWhileCaptureRemainsPaused()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic account");
        var peer = new TelegramPeer(TelegramPeerKind.Group, 300);
        var principal = PrincipalFixture.Local(1);
        var client = new SyntheticClient(new Authorized(222))
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Unbacked group")])),
        };
        var owner = new TelegramAccounts(archive, (_, _) => client);
        try
        {
            await owner.BeginAsync(principal, account.Scope, "+15550100001");
            var old = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await owner.ControlAsync(principal, account.Scope, TelegramAccountControl.Pause);
            Assert.IsFalse(archive.TryPublishTelegramDiscovery(old, [new DiscoveredTelegramChat(peer, "Stale page")]));
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            Assert.AreEqual("Unbacked group", chat.Name);
            Assert.IsFalse(chat.Selected);
            Assert.IsNull(archive.ReadTelegramLivePlan(account.Scope));
            Assert.AreEqual(0, fixture.Scalar("SELECT count(*) FROM ArchiveJob"));
        }
        finally { await owner.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task LiveDifferenceRestartsFromTheCommittedPositionAfterAnInFlightPageIsFenced()
    {
        using var fixture = new Fixture();
        var account = fixture.Archive.CreateTelegramAccount(1, "Synthetic account");
        var peer = new TelegramPeer(TelegramPeerKind.Group, 300);
        var client = new SyntheticClient(new Authorized(222))
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic live group")])),
        };
        var owner = new TelegramAccounts(fixture.Archive, (_, _) => client);
        try
        {
            await owner.BeginAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, "+15550100001");
            await owner.DiscoverAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, restart: true);
            var chat = fixture.Archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            fixture.Archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var active = fixture.Archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            var live = new TelegramLiveCapture(fixture.Archive);
            var now = DateTime.UnixEpoch.AddDays(1);
            var starting = new TelegramCommonPosition(50, 0, 1, now);
            var received = starting with { Pts = 51 };
            var requests = new List<TelegramCommonPosition>();
            var reply = new TelegramDifferencePage<TelegramCommonPosition>(received,
                [new MessageObservation(peer, 40, new SourceTransition(0, 51), [1], new PresentMessage("Synthetic live post", []))], false);
            var source = new SyntheticLiveSource(starting, async position =>
            {
                requests.Add(position);
                if (requests.Count == 1)
                    await owner.ControlAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, TelegramAccountControl.Pause);
                return reply;
            });

            await live.ReceiveAsync(AccessAdmission.ResolveRuntime(active), active, source);
            Assert.AreEqual(1, fixture.Archive.ReadLiveResume(account.Scope).Receipt);
            await live.ReceiveAsync(AccessAdmission.ResolveRuntime(active), active, source);
            Assert.AreEqual(1, fixture.Archive.ReadLiveResume(account.Scope).Receipt);
            Assert.AreEqual(0, fixture.Scalar("SELECT count(*) FROM MessageObservationRow"));
            await owner.ControlAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, TelegramAccountControl.Resume);

            active = fixture.Archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await live.ReceiveAsync(AccessAdmission.ResolveRuntime(active), active, source);
            var resumed = fixture.Archive.ReadLiveResume(account.Scope);
            Assert.AreEqual(2, resumed.Receipt);
            Assert.AreEqual(received, TelegramReceiveCheckpoint.Read(resumed.Position).Common);
            CollectionAssert.AreEqual(new[] { starting, starting }, requests);
            Assert.AreEqual(1, fixture.Scalar("SELECT count(*) FROM MessageObservationRow"));
        }
        finally
        {
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task ChannelPositionAndPeerCacheRecoverTogetherWithoutReplacingTheCommonPosition()
    {
        using var fixture = new Fixture();
        var account = fixture.Archive.CreateTelegramAccount(1, "Synthetic channel account");
        var channel = new TelegramPeer(TelegramPeerKind.Channel, 100);
        var location = ImmutableArray.Create<byte>(5, 10, 15);
        var client = new SyntheticClient(new Authorized(444))
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(channel, "Synthetic channel")])),
        };
        var owner = new TelegramAccounts(fixture.Archive, (_, _) => client);
        try
        {
            await owner.BeginAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, "+15550100001");
            await owner.DiscoverAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, restart: true);
            var chat = fixture.Archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            fixture.Archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var plan = fixture.Archive.ReadTelegramLivePlan(account.Scope)!;
            CollectionAssert.AreEqual(new[] { channel.Id }, plan.Channels.ToArray());
            var capture = new TelegramLiveCapture(fixture.Archive);
            var common = new TelegramCommonPosition(7, 0, 1, DateTime.UnixEpoch.AddDays(1));
            var bootstrap = new SyntheticLiveSource(common, _ => throw new AssertFailedException("No common difference expected"));
            await capture.ReceiveAsync(AccessAdmission.ResolveRuntime(plan.Authority), plan.Authority, bootstrap);
            var checks = new CaptureLiveness(TimeProvider.System);
            var quietCapture = new TelegramLiveCapture(fixture.Archive, liveness: checks);
            var quiet = new SyntheticLiveSource(common, saved => Task.FromResult(
                new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false)));
            await quietCapture.ReceiveAsync(AccessAdmission.ResolveRuntime(plan.Authority), plan.Authority, quiet);
            Assert.IsTrue(checks.Read(plan.Authority) is { Fresh: true });
            Assert.AreEqual(1L, fixture.Archive.ReadLiveResume(account.Scope).Receipt);
            var channelSource = new SyntheticLiveSource(common, _ => throw new AssertFailedException("No common difference expected"))
            {
                Channel = (actual, previous, protectedPeers) =>
                {
                    Assert.AreEqual(channel, actual);
                    CollectionAssert.AreEqual(previous is null ? [] : location.ToArray(), protectedPeers.ToArray());
                    return previous is null
                        ? new TelegramChannelRead(new(30, [], false, CaptureCoverage.Unverified), location)
                        : new TelegramChannelRead(new(31,
                            [new MessageObservation(channel, 9, new SourceTransition(channel.Id, 31), [1], new DeletedMessage())], false), location);
                },
            };
            await capture.ReceiveChannelAsync(AccessAdmission.ResolveRuntime(plan.Authority), plan.Authority, channelSource, channel);
            await capture.ReceiveChannelAsync(AccessAdmission.ResolveRuntime(plan.Authority), plan.Authority, channelSource, channel);
            var committed = fixture.Archive.ReadLiveResume(account.Scope);
            var checkpoint = TelegramReceiveCheckpoint.Read(committed.Position);
            Assert.AreEqual(common, checkpoint.Common);
            Assert.AreEqual(31, checkpoint.Channels[channel.Id]);
            Assert.IsTrue(committed.ProtectedPeers.AsSpan().SequenceEqual(location.AsSpan()));
            Assert.AreEqual(3L, committed.Receipt);
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM MessageObservationRow WHERE deleted"));
        }
        finally
        {
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task BackfillRestartsAtTheCommittedPageAndPreservesTheLiveProjection()
    {
        using var fixture = new Fixture();
        var account = fixture.Archive.CreateTelegramAccount(1, "Synthetic archive account");
        var peer = new TelegramPeer(TelegramPeerKind.Group, 78);
        var client = new SyntheticClient(new Authorized(123))
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic archive group")])),
        };
        var owner = new TelegramAccounts(fixture.Archive, (_, _) => client);
        try
        {
            await owner.BeginAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, "+15550100001");
            await owner.DiscoverAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, restart: true);
            var chat = fixture.Archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            fixture.Archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var active = fixture.Archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            fixture.Archive.CommitLive(new LiveCaptureBatch(active, 0, Guid.NewGuid(), null,
                [new MessageObservation(peer, 7, new SourceTransition(0, 8), [1], new PresentMessage("live", []))]));

            var first = fixture.Archive.TryClaimTelegramHistory(active)!;
            Assert.IsTrue(first.Backfill);
            var older = new MessageObservation(peer, 7, null, [2], new PresentMessage("older backfill", []));
            var page = new TelegramHistoryPage(first.Request, 7, 7, [older]);
            Assert.IsTrue(fixture.Archive.TryCommitTelegramHistory(first, page));
            Assert.IsFalse(fixture.Archive.TryCommitTelegramHistory(first, page));

            var pending = fixture.Archive.TryClaimTelegramHistory(active)!;
            Assert.AreEqual(new TelegramHistoryRequest(peer, 7, 7), pending.Request);
            await owner.ControlAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, TelegramAccountControl.Pause);
            Assert.IsFalse(fixture.Archive.TryCommitTelegramHistory(pending, new TelegramHistoryPage(pending.Request, 0, 7, [])));
            await owner.ControlAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, TelegramAccountControl.Resume);
            active = fixture.Archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            var retried = fixture.Archive.TryClaimTelegramHistory(active)!;
            Assert.AreEqual(pending.Request, retried.Request);
            Assert.AreNotEqual(pending.Attempt, retried.Attempt);
            Assert.IsTrue(fixture.Archive.TryCommitTelegramHistory(retried, new TelegramHistoryPage(retried.Request, 0, 7, [])));
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE kind = 4 AND status = 7"));
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM CaptureBatch WHERE origin = 2"));
            Assert.AreEqual(1L, fixture.Scalar("SELECT receipt FROM SourceCheckpoint"));
            Assert.AreEqual(1L, fixture.Scalar("""
                SELECT count(*) FROM CurrentConversation AS current JOIN MessageObservationRow AS observation
                    ON observation.Id = current.ObservationId WHERE observation.body = 'live'
                """));
        }
        finally
        {
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task TooOldCursorReseedsOnlyWithDurableGapAndReconciliation()
    {
        using var fixture = new Fixture();
        var account = fixture.Archive.CreateTelegramAccount(1, "Synthetic gap account");
        var peer = new TelegramPeer(TelegramPeerKind.Group, 78);
        var client = new SyntheticClient(new Authorized(123))
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic gap group")])),
        };
        var owner = new TelegramAccounts(fixture.Archive, (_, _) => client);
        try
        {
            await owner.BeginAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, "+15550100001");
            await owner.DiscoverAsync(PrincipalFixture.Local(account.Scope.WorkspaceId), account.Scope, restart: true);
            var chat = fixture.Archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            fixture.Archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var authority = fixture.Archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            var capture = new TelegramLiveCapture(fixture.Archive);
            var previous = new TelegramCommonPosition(100, 0, 1, DateTime.UnixEpoch.AddDays(1));
            var fresh = previous with { Pts = 400, Date = previous.Date.AddSeconds(10) };
            await capture.ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, new SyntheticLiveSource(previous, _ => throw new AssertFailedException("Expected bootstrap")));

            var source = new SyntheticLiveSource(fresh, _ => Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(
                null, [], false, CaptureCoverage.Interrupted, RecoveryFloor: 350)));
            fixture.Execute("""
                CREATE TRIGGER stop_gap BEFORE INSERT ON CoverageInterval WHEN NEW.reason = 2
                BEGIN SELECT RAISE(ABORT, 'synthetic gap write failure'); END;
                """);
            await Assert.ThrowsExactlyAsync<SqliteException>(() => capture.ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, source));
            Assert.AreEqual(previous, TelegramReceiveCheckpoint.Read(fixture.Archive.ReadLiveResume(account.Scope).Position).Common);
            Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE kind = 2"));

            fixture.Execute("DROP TRIGGER stop_gap");
            await capture.ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, source);
            var recovered = TelegramReceiveCheckpoint.Read(fixture.Archive.ReadLiveResume(account.Scope).Position);
            Assert.AreEqual(fresh, recovered.Common);
            Assert.IsTrue(recovered.CommonHole);
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM CoverageInterval WHERE reason = 2"));
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM ArchiveJob WHERE kind = 2"));
        }
        finally
        {
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task FaultedClientBacksOffThenRemountsTheSavedSessionAndResumesTheDurableCheckpoint()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic recovery account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 301);
        var initial = new TelegramCommonPosition(50, 0, 1, DateTime.UnixEpoch.AddDays(1));
        var clock = new CaptureClock();
        var contact = new CaptureLiveness(clock);
        var events = new CaptureDiagnostics();
        int failures = 0;
        var faulty = new SyntheticCaptureClient(initial, saved =>
        {
            Assert.AreEqual(initial, saved);
            Interlocked.Increment(ref failures);
            return Task.FromException<TelegramDifferencePage<TelegramCommonPosition>>(
                new TelegramCaptureUnavailableException(clock.GetUtcNow(), phase: DiagnosticPhase.SourceConnection,
                    kind: TelegramCaptureFailureKind.ClientConnection));
        })
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic recovery group")])),
        };
        int recoveredPolls = 0;
        var advanced = initial with { Pts = 51 };
        var recovered = new SyntheticCaptureClient(initial, saved =>
        {
            if (Interlocked.Increment(ref recoveredPolls) <= 2)
                Assert.AreEqual(initial, saved);
            return Task.FromResult(recoveredPolls == 1 ? new(saved, [], false) : new TelegramDifferencePage<TelegramCommonPosition>(advanced,
                [new MessageObservation(peer, 40, new SourceTransition(0, 51), [1], new PresentMessage("Synthetic recovered delta", []))], false));
        });
        int mounts = 0;
        var owner = new TelegramAccounts(archive, (_, requireExisting) =>
        {
            if (Interlocked.Increment(ref mounts) == 1)
                return faulty;
            Assert.IsTrue(requireExisting);
            Assert.IsTrue(faulty.Disposed);
            return recovered;
        }, diagnostics: new WorkerDiagnostics(Guid.NewGuid(), events), liveness: contact, captureClock: clock);

        try
        {
            var authorized = await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var initialAuthority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await new TelegramLiveCapture(archive).ReceiveAsync(AccessAdmission.ResolveRuntime(initialAuthority), initialAuthority, faulty);
            await owner.StartAsync(CancellationToken.None);

            for (int expectedFailures = 1; expectedFailures <= 3; expectedFailures++)
            {
                await UntilAsync(() => Volatile.Read(ref failures) == expectedFailures &&
                    contact.ReadRetry(account.Scope, authorized.Authorization.Generation) is { } retry && retry.At > clock.GetUtcNow());
                Assert.AreEqual(1, Volatile.Read(ref mounts));
                Assert.AreEqual(1L, archive.ReadLiveResume(account.Scope).Receipt);
                clock.Advance(TimeSpan.FromSeconds(12));
            }

            await UntilAsync(() => archive.ReadTelegramLivePlan(account.Scope) is { } plan && contact.Read(plan.Authority) is { Fresh: true } &&
                events.Entries.Any(entry => entry.Event == DiagnosticEvent.CaptureResumed));
            Assert.AreEqual(2, Volatile.Read(ref mounts));
            Assert.AreEqual(3, Volatile.Read(ref failures));
            Assert.AreEqual(authorized.Authorization.Generation, archive.ReadTelegramAccount(account.Scope)!.Authorization.Generation);
            var durable = archive.ReadLiveResume(account.Scope);
            Assert.AreEqual(initial, TelegramReceiveCheckpoint.Read(durable.Position).Common);
            Assert.IsTrue(durable.Receiving);
            Assert.IsTrue(archive.ReadTelegramCaptureHealth(account.Scope)!.Value.KnownGap);
            Assert.IsNull(contact.ReadRetry(account.Scope, authorized.Authorization.Generation));
            Assert.IsTrue(events.Entries.Any(entry => entry is
                { Event: DiagnosticEvent.CaptureResumed, Count: 3, Phase: DiagnosticPhase.SourceConnection,
                  FirstOccurredAt: not null, LastOccurredAt: not null }));
            Assert.HasCount(1, events.Entries.Where(entry => entry.Event == DiagnosticEvent.TelegramRetry).ToArray());
            clock.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => TelegramReceiveCheckpoint.Read(archive.ReadLiveResume(account.Scope).Position).Common == advanced);
            Assert.AreEqual(1L, fixture.Scalar("SELECT count(*) FROM MessageObservationRow"));
        }
        finally { await owner.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task PeerDenialAllowsOtherLiveReadsAndSharedWaitDelaysThemUntilConfirmedRevocation()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic restricted account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Channel, 302);
        var initial = new TelegramCommonPosition(50, 0, 1, DateTime.UnixEpoch.AddDays(1));
        var clock = new CaptureClock();
        var contact = new CaptureLiveness(clock);
        var floodUntil = clock.GetUtcNow().AddMinutes(5);
        int common = 0;
        int channel = 0;
        var client = new SyntheticCaptureClient(initial, saved => Interlocked.Increment(ref common) switch
        {
            1 => Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false)),
            2 => Task.FromException<TelegramDifferencePage<TelegramCommonPosition>>(
                new TelegramCaptureUnavailableException(floodUntil, floodWait: true)),
            _ => Task.FromException<TelegramDifferencePage<TelegramCommonPosition>>(new TelegramSourceAuthorizationLostException()),
        })
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic private channel")])),
            ReadChannel = (_, _, _) =>
            {
                Interlocked.Increment(ref channel);
                return Task.FromException<TelegramChannelRead?>(new TelegramCaptureUnavailableException(clock.GetUtcNow().AddMinutes(10),
                    kind: TelegramCaptureFailureKind.PeerAccess));
            },
        };
        var owner = new TelegramAccounts(archive, (_, _) => client, liveness: contact, captureClock: clock);
        try
        {
            var authorized = await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await new TelegramLiveCapture(archive).ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, client);
            await owner.StartAsync(CancellationToken.None);
            await UntilAsync(() => archive.ReadTelegramLivePlan(account.Scope) is { } current && contact.Read(current.Authority) is { Fresh: true });
            clock.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => Volatile.Read(ref channel) == 1);
            clock.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => contact.ReadRetry(account.Scope, authorized.Authorization.Generation)?.At == floodUntil);
            Assert.AreEqual(2, Volatile.Read(ref common));
            Assert.AreEqual(2L, archive.ReadLiveResume(account.Scope).Receipt);

            await owner.ControlAsync(principal, account.Scope, TelegramAccountControl.Pause);
            clock.Advance(TimeSpan.FromMinutes(1));
            await owner.ControlAsync(principal, account.Scope, TelegramAccountControl.Resume);
            Assert.AreEqual(floodUntil, contact.ReadRetry(account.Scope, authorized.Authorization.Generation)?.At);
            Assert.AreEqual(2, Volatile.Read(ref common));

            clock.Advance(TimeSpan.FromMinutes(5));
            await UntilAsync(() => archive.ReadTelegramAccount(account.Scope)?.Authorization.Phase is
                TelegramAccountPhase.Interrupted { Problem.Kind: TelegramLoginProblem.FreshLoginRequired });
            Assert.AreEqual(3, Volatile.Read(ref common));
            Assert.IsTrue(archive.ReadTelegramCaptureHealth(account.Scope)!.Value.KnownGap);
        }
        finally { await owner.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FileThrottleUsesTheExplicitProviderRetryScope(bool originalTransferOnly)
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic media wait account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 304);
        var initial = new TelegramCommonPosition(50, 0, 1, DateTime.UnixEpoch.AddDays(1));
        var clock = new CaptureClock();
        var contact = new CaptureLiveness(clock);
        int polls = 0;
        var mediaWait = clock.GetUtcNow().AddMinutes(5);
        var client = new SyntheticCaptureClient(initial, saved =>
        {
            Interlocked.Increment(ref polls);
            return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false));
        })
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic media group")])),
            ReadOriginal = (_, _) => Task.FromException<TelegramOriginalChunk>(
                new TelegramCaptureUnavailableException(mediaWait, floodWait: true, phase: DiagnosticPhase.FileRequest,
                    retryScope: originalTransferOnly ? TelegramRetryScope.OriginalTransfer : TelegramRetryScope.Account)),
        };
        var owner = new TelegramAccounts(archive, (_, _) => client,
            media: new ArchiveMediaDownloader(archive, new StoreWithFreeSpace()), liveness: contact, captureClock: clock);
        try
        {
            await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await new TelegramLiveCapture(archive).ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, client);
            var attachment = new CapturedMedia(CapturedMediaKind.Photo, 98, "image/png", "synthetic.png", 128,
                ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.Photo);
            Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(new(authority, 1, Guid.NewGuid(), null,
                [new MessageObservation(peer, 99, new(0, 51), [2], new PresentMessage("Synthetic attachment", [attachment]))])));

            await owner.StartAsync(CancellationToken.None);
            await UntilAsync(() => fixture.Scalar($"SELECT count(*) FROM ArchiveJob WHERE Kind = {(int)ArchiveJobKind.Media} AND Condition = {(int)ArchiveJobCondition.Telegram}") == 1);
            var retryScope = originalTransferOnly ? DashboardCaptureRetryScope.OriginalTransfer : DashboardCaptureRetryScope.Telegram;
            await UntilAsync(() => contact.ReadRetry(account.Scope, authority.Generation)?.Scope == retryScope);
            int previousPolls = Volatile.Read(ref polls);
            if (originalTransferOnly)
            {
                clock.Advance(TimeSpan.FromSeconds(5));
                await UntilAsync(() => Volatile.Read(ref polls) > previousPolls);
                Assert.IsTrue(archive.ReadLiveResume(account.Scope).Receiving);
            }
            else
            {
                var saved = archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase;
                Assert.AreEqual(new TelegramAccountPhase.Connected(false, mediaWait), saved);
                Assert.IsFalse(archive.ReadLiveResume(account.Scope).Receiving);
            }
        }
        finally { await owner.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task StopFencesAnInFlightLivePageBeforeDrainingTheClient()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic stopping account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 303);
        var initial = new TelegramCommonPosition(50, 0, 1, DateTime.UnixEpoch.AddDays(1));
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<TelegramDifferencePage<TelegramCommonPosition>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new SyntheticCaptureClient(initial, _ =>
        {
            requested.TrySetResult();
            return late.Task;
        })
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic stopping group")])),
        };
        var owner = new TelegramAccounts(archive, (_, _) => client);
        Task? stopped = null;
        try
        {
            await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await new TelegramLiveCapture(archive).ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, client);
            await owner.StartAsync(CancellationToken.None);
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            stopped = owner.StopAsync(CancellationToken.None);
            await stopped.WaitAsync(TimeSpan.FromSeconds(10));
            late.SetResult(new(initial with { Pts = 51 },
                [new MessageObservation(peer, 40, new SourceTransition(0, 51), [1], new PresentMessage("Late synthetic page", []))], false));
            Assert.AreEqual(1L, archive.ReadLiveResume(account.Scope).Receipt);
            Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM MessageObservationRow"));
            Assert.IsTrue(client.Disposed);
        }
        finally
        {
            late.TrySetCanceled();
            await (stopped ?? owner.StopAsync(CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task PersistedSharedWaitDefersSessionVerificationAfterRestart()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic restart wait account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var clock = new CaptureClock();
        var retryAt = clock.GetUtcNow().AddMinutes(3);
        var first = new TelegramAccounts(archive, (_, _) => new SyntheticClient(new Authorized(222)));
        TelegramAccountSnapshot signedIn;
        try
        {
            signedIn = await first.BeginAsync(principal, account.Scope, "+15550100001");
            Assert.IsNotNull(archive.TrySaveTelegramAuthorization(signedIn,
                signedIn.Authorization with { Phase = new TelegramAccountPhase.Connected(false, retryAt) }));
        }
        finally { await first.StopAsync(CancellationToken.None); }

        var contact = new CaptureLiveness(clock);
        int mounts = 0;
        var restored = new TelegramAccounts(archive, (_, requireExisting) =>
        {
            Assert.IsTrue(requireExisting);
            Interlocked.Increment(ref mounts);
            return new SyntheticClient(new Authorized(222));
        }, liveness: contact, captureClock: clock);
        try
        {
            await restored.StartAsync(CancellationToken.None);
            Assert.AreEqual(new TelegramAccountPhase.Connected(false, retryAt), archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase);
            Assert.AreEqual(new DashboardCaptureRetry(retryAt, DashboardCaptureRetryScope.Telegram),
                contact.ReadRetry(account.Scope, signedIn.Authorization.Generation));
            Assert.AreEqual(0, Volatile.Read(ref mounts));
            clock.Advance(TimeSpan.FromMinutes(4));
            await UntilAsync(() => archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase == new TelegramAccountPhase.Connected(false));
            Assert.AreEqual(1, Volatile.Read(ref mounts));
        }
        finally { await restored.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task DisconnectFencesCaptureImmediatelyAndHonorsTheSavedTelegramWaitAcrossRestart()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic disconnect wait account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var clock = new CaptureClock();
        var retryAt = clock.GetUtcNow().AddMinutes(3);
        var client = new SyntheticClient(new Authorized(222));
        var first = new TelegramAccounts(archive, (_, _) => client, captureClock: clock);
        try
        {
            var signedIn = await first.BeginAsync(principal, account.Scope, "+15550100001");
            Assert.IsNotNull(archive.TrySaveTelegramAuthorization(signedIn,
                signedIn.Authorization with { Phase = new TelegramAccountPhase.Connected(false, retryAt) }));
            var pending = await first.ControlAsync(principal, account.Scope, TelegramAccountControl.Disconnect);
            Assert.AreEqual(new TelegramAccountPhase.Revoking(new(TelegramLoginProblem.Wait, retryAt)), pending.Authorization.Phase);
            Assert.IsNull(archive.ReadTelegramLivePlan(account.Scope));
            Assert.IsEmpty(client.RevocationRequests);
        }
        finally { await first.StopAsync(CancellationToken.None); }

        var restoredClient = new SyntheticClient(new Authorized(222));
        int mounts = 0;
        var restored = new TelegramAccounts(archive, (_, requireExisting) =>
        {
            Assert.IsTrue(requireExisting);
            Interlocked.Increment(ref mounts);
            return restoredClient;
        }, captureClock: clock);
        try
        {
            await restored.StartAsync(CancellationToken.None);
            Assert.ThrowsExactly<TelegramAccountConflictException>(() =>
                restored.ControlAsync(principal, account.Scope, TelegramAccountControl.RetryRevocation));
            Assert.AreEqual(0, Volatile.Read(ref mounts));
            clock.Advance(TimeSpan.FromMinutes(4));
            await UntilAsync(() => archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase is TelegramAccountPhase.Disconnected);
            Assert.AreEqual(1, Volatile.Read(ref mounts));
            Assert.HasCount(1, restoredClient.RevocationRequests);
        }
        finally { await restored.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task ManualVerificationCannotReuseAClientAfterItsVerificationDeadline()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic stalled verification account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var clock = new CaptureClock();
        var contact = new CaptureLiveness(clock);
        var late = new TaskCompletionSource<TelegramLoginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        int oldVerifications = 0;
        var stalled = new SyntheticClient(new Authorized(222))
        {
            Verify = () =>
            {
                Interlocked.Increment(ref oldVerifications);
                return late.Task;
            },
        };
        int mounts = 0;
        var owner = new TelegramAccounts(archive, (_, _) => Interlocked.Increment(ref mounts) == 1
            ? stalled : new SyntheticClient(new Authorized(222)), liveness: contact, captureClock: clock,
            requestTimeout: TimeSpan.FromMilliseconds(100));
        try
        {
            var connected = await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.StartAsync(CancellationToken.None);
            await UntilAsync(() => contact.ReadRetry(account.Scope, connected.Authorization.Generation)?.Scope == DashboardCaptureRetryScope.Connection);
            Assert.ThrowsExactly<TelegramAccountConflictException>(() =>
                owner.ControlAsync(principal, account.Scope, TelegramAccountControl.RetryVerification));
            Assert.AreEqual(1, Volatile.Read(ref oldVerifications));
            Assert.AreEqual(1, Volatile.Read(ref mounts));

            clock.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase is TelegramAccountPhase.Connected);
            Assert.AreEqual(2, Volatile.Read(ref mounts));
            Assert.IsTrue(stalled.Disposed);
            late.SetResult(new Failed(TelegramLoginProblem.FreshLoginRequired));
            Assert.IsInstanceOfType<TelegramAccountPhase.Connected>(archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase);
        }
        finally
        {
            late.TrySetCanceled();
            await owner.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task DisconnectReplacesTheTimedOutVerificationClientAndKeepsAnUnknownLogoutManual()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic timed logout account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var verifyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var verify = new TaskCompletionSource<TelegramLoginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logout = new TaskCompletionSource<TelegramLoginReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new SyntheticClient(new Authorized(222))
        {
            Verify = () => { verifyStarted.TrySetResult(); return verify.Task; },
        };
        var next = new SyntheticClient(new Authorized(222)) { Revoke = _ => logout.Task };
        int mounts = 0;
        long generation = 0;
        var first = new TelegramAccounts(archive, (binding, requireExisting) =>
        {
            if (Interlocked.Increment(ref mounts) == 1)
                return old;
            Assert.IsTrue(requireExisting);
            Assert.AreEqual(generation, binding.Generation);
            Assert.IsTrue(old.Disposed);
            return next;
        }, requestTimeout: TimeSpan.FromSeconds(1));
        try
        {
            var signedIn = await first.BeginAsync(principal, account.Scope, "+15550100001");
            generation = signedIn.Authorization.Generation;
            await first.StartAsync(CancellationToken.None);
            await verifyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var pending = await first.ControlAsync(principal, account.Scope, TelegramAccountControl.Disconnect).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(new TelegramAccountPhase.Revoking(new(TelegramLoginProblem.RevocationUnconfirmed)), pending.Authorization.Phase);
            Assert.IsNotNull(pending.Authorization.Registration);
            Assert.IsEmpty(old.RevocationRequests);
            Assert.HasCount(1, next.RevocationRequests);
            Assert.IsTrue(next.Disposed);
            verify.SetResult(new Authorized(222));
            logout.SetResult(new Revoked());
        }
        finally
        {
            verify.TrySetCanceled();
            logout.TrySetCanceled();
            await first.StopAsync(CancellationToken.None);
        }

        int restoredMounts = 0;
        var restored = new TelegramAccounts(archive, (binding, requireExisting) =>
        {
            Interlocked.Increment(ref restoredMounts);
            Assert.AreEqual(generation, binding.Generation);
            Assert.IsTrue(requireExisting);
            return new SyntheticClient(new Authorized(222));
        });
        try
        {
            await restored.StartAsync(CancellationToken.None);
            Assert.AreEqual(0, Volatile.Read(ref restoredMounts));
            var disconnected = await restored.ControlAsync(principal, account.Scope, TelegramAccountControl.RetryRevocation);
            Assert.IsInstanceOfType<TelegramAccountPhase.Disconnected>(disconnected.Authorization.Phase);
            Assert.AreEqual(1, Volatile.Read(ref restoredMounts));
        }
        finally { await restored.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task RecoveryRestoresDiscoveryAfterTheLastSelectedChatIsDeselected()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic no-selection recovery account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 306);
        var initial = new TelegramCommonPosition(50, 0, 1, DateTime.UnixEpoch.AddDays(1));
        var clock = new CaptureClock();
        var contact = new CaptureLiveness(clock);
        var failed = new SyntheticCaptureClient(initial, _ => Task.FromException<TelegramDifferencePage<TelegramCommonPosition>>(
            new TelegramCaptureRequestTimeoutException()))
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic initially selected group")])),
        };
        int replacementPolls = 0;
        var replacement = new SyntheticCaptureClient(initial, saved =>
        {
            Interlocked.Increment(ref replacementPolls);
            return Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false));
        })
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.Group, 307),
                "Synthetic discoverable group")])),
        };
        int mounts = 0;
        var owner = new TelegramAccounts(archive, (_, _) => Interlocked.Increment(ref mounts) == 1 ? failed : replacement,
            liveness: contact, captureClock: clock);
        try
        {
            var signedIn = await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            var selection = archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)])!;
            var initialAuthority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await new TelegramLiveCapture(archive).ReceiveAsync(AccessAdmission.ResolveRuntime(initialAuthority), initialAuthority, failed);
            await owner.StartAsync(CancellationToken.None);
            await UntilAsync(() => contact.ReadRetry(account.Scope, signedIn.Authorization.Generation)?.Scope == DashboardCaptureRetryScope.Connection);
            Assert.IsNotNull(archive.TrySetTelegramSelection(account.Scope, selection.Desired, [new TelegramSelectionEdit(chat.Id, false)]));

            clock.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => Volatile.Read(ref mounts) == 2 && contact.ReadRetry(account.Scope, signedIn.Authorization.Generation) is null);
            Task<bool>? discover = null;
            await UntilAsync(() =>
            {
                try { discover = owner.DiscoverAsync(principal, account.Scope, restart: true); }
                catch (TelegramAccountConflictException) { return false; }
                return true;
            });
            await discover!;
            Assert.IsTrue(archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Any(item => item.Name == "Synthetic discoverable group"));
            Assert.AreEqual(0, Volatile.Read(ref replacementPolls));
        }
        finally { await owner.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task HungClientDropsOutstandingReadsAndIgnoresItsLateAuthorizationLoss()
    {
        using var fixture = new Fixture();
        var archive = fixture.Archive;
        var account = archive.CreateTelegramAccount(1, "Synthetic hung client account");
        var principal = PrincipalFixture.Local(account.Scope.WorkspaceId);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 305);
        var initial = new TelegramCommonPosition(50, 0, 1, DateTime.UnixEpoch.AddDays(1));
        var clock = new CaptureClock();
        var contact = new CaptureLiveness(clock);
        var liveCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bulkCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var liveBlocked = new TaskCompletionSource<TelegramDifferencePage<TelegramCommonPosition>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bulkBlocked = new TaskCompletionSource<TelegramHistoryPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = new SyntheticHistoryCaptureClient(initial, _ =>
        {
            liveCalled.TrySetResult();
            return liveBlocked.Task;
        }, () =>
        {
            bulkCalled.TrySetResult();
            return bulkBlocked.Task;
        })
        {
            Discover = publish => Task.FromResult(publish([new DiscoveredTelegramChat(peer, "Synthetic hung client group")])),
        };
        var fresh = new SyntheticCaptureClient(initial, saved => Task.FromResult(new TelegramDifferencePage<TelegramCommonPosition>(saved, [], false)));
        int mounted = 0;
        var owner = new TelegramAccounts(archive, (_, _) => Interlocked.Increment(ref mounted) == 1 ? old : fresh,
            liveness: contact, captureClock: clock, requestTimeout: TimeSpan.FromSeconds(2));
        try
        {
            var authorized = await owner.BeginAsync(principal, account.Scope, "+15550100001");
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            var authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            await new TelegramLiveCapture(archive).ReceiveAsync(AccessAdmission.ResolveRuntime(authority), authority, old);
            await owner.StartAsync(CancellationToken.None);
            await Task.WhenAll(liveCalled.Task, bulkCalled.Task).WaitAsync(TimeSpan.FromSeconds(10));
            await UntilAsync(() => contact.ReadRetry(account.Scope, authorized.Authorization.Generation)?.Scope == DashboardCaptureRetryScope.Connection);
            clock.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => Volatile.Read(ref mounted) == 2 && archive.ReadTelegramLivePlan(account.Scope) is { } current &&
                contact.Read(current.Authority) is { Fresh: true });
            Assert.IsTrue(old.Disposed);

            bulkBlocked.SetException(new TelegramSourceAuthorizationLostException());
            liveBlocked.SetResult(new(initial with { Pts = 51 },
                [new MessageObservation(peer, 40, new SourceTransition(0, 51), [1], new PresentMessage("Stale synthetic page", []))], false));
            await owner.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsInstanceOfType<TelegramAccountPhase.Connected>(archive.ReadTelegramAccount(account.Scope)!.Authorization.Phase);
            Assert.AreEqual(0L, fixture.Scalar("SELECT count(*) FROM MessageObservationRow"));
        }
        finally
        {
            liveBlocked.TrySetCanceled();
            bulkBlocked.TrySetCanceled();
            if (!fresh.Disposed)
                await owner.StopAsync(CancellationToken.None);
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }

    private sealed class CaptureClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref _ticks, elapsed.Ticks);
    }

    private sealed class CaptureDiagnostics : IWorkerDiagnostics
    {
        internal System.Collections.Concurrent.ConcurrentQueue<DiagnosticEntry> Entries { get; } = new();

        public void Write(Guid run, DiagnosticEntry entry) => Entries.Enqueue(entry);
    }

    private class SyntheticCaptureClient(TelegramCommonPosition initial,
        Func<TelegramCommonPosition, Task<TelegramDifferencePage<TelegramCommonPosition>>> read)
        : SyntheticClient(new Authorized(222)), ITelegramLiveSource, ITelegramOriginalSource
    {
        internal Func<TelegramPeer, int?, ImmutableArray<byte>, Task<TelegramChannelRead?>> ReadChannel { get; init; } =
            (_, _, _) => Task.FromResult<TelegramChannelRead?>(null);
        internal Func<TelegramOriginalRequest, long, Task<TelegramOriginalChunk>> ReadOriginal { get; init; } =
            (_, _) => throw new AssertFailedException("The fixture did not configure original acquisition.");

        public Task<TelegramCommonPosition> ReadCommonPositionAsync() => Task.FromResult(initial);

        public Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved) => read(saved);

        public Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers) =>
            ReadChannel(channel, saved, peers);

        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset) => ReadOriginal(request, offset);
    }

    private sealed class SyntheticHistoryCaptureClient(TelegramCommonPosition initial,
        Func<TelegramCommonPosition, Task<TelegramDifferencePage<TelegramCommonPosition>>> read, Func<Task<TelegramHistoryPage>> history)
        : SyntheticCaptureClient(initial, read), ITelegramHistorySource
    {
        public Task<TelegramHistoryPage> ReadHistoryAsync(TelegramHistoryRequest request, ImmutableArray<byte> peers) => history();
    }

    private sealed class StoreWithFreeSpace : IBinaryStore
    {
        public long AvailableBytes => long.MaxValue;
        public void Stage(MediaObjectKey key, MediaChunk chunk, ReadOnlySpan<byte> bytes) => throw new AssertFailedException();
        public void Publish(MediaManifest manifest) => throw new AssertFailedException();
        public void VerifyPublished(MediaManifest manifest) => throw new AssertFailedException();
        public void VerifyRecovery(MediaManifest manifest, MediaRecoveryPhase phase) => throw new AssertFailedException();
        public void MoveVerifiedStage(MediaObjectKey key, long length) => throw new AssertFailedException();
        public void VerifyTransferChunk(MediaObjectKey key, long length, MediaChunk? chunk, bool published) => throw new AssertFailedException();
        public IPublishedOriginal OpenPublishedOriginal(MediaObjectKey key, long length) => throw new AssertFailedException();
        public void DeleteErasedObject(MediaObjectKey key) => throw new AssertFailedException();
        public Task CopyPublishedRangeAsync(MediaManifest manifest, long start, long length, Stream destination, CancellationToken cancellationToken) =>
            throw new AssertFailedException();
    }

    private sealed class SyntheticLiveSource(TelegramCommonPosition initial,
        Func<TelegramCommonPosition, Task<TelegramDifferencePage<TelegramCommonPosition>>> read) : ITelegramLiveSource
    {
        internal Func<TelegramPeer, int?, ImmutableArray<byte>, TelegramChannelRead?> Channel { get; init; } = (_, _, _) => null;

        public Task<TelegramCommonPosition> ReadCommonPositionAsync() => Task.FromResult(initial);

        public Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved) => read(saved);

        public Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers) =>
            Task.FromResult(Channel(channel, saved, peers));
    }

    private class SyntheticClient(TelegramLoginReply initial) : ITelegramAccountClient
    {
        internal Func<Task<TelegramLoginReply>> SubmitCode { get; init; } = () => Task.FromResult(initial);
        internal Func<Task<TelegramLoginReply>> SubmitPassword { get; init; } = () => Task.FromResult(initial);
        internal Func<Task<TelegramLoginReply>> Verify { get; init; } = () => Task.FromResult(initial);
        internal Queue<TelegramLoginReply> Revocations { get; init; } = new([new Revoked()]);
        internal Func<bool, Task<TelegramLoginReply>>? Revoke { get; init; }
        internal Func<Func<IReadOnlyList<DiscoveredTelegramChat>, bool>, Task<bool>> Discover { get; init; } =
            publish => Task.FromResult(publish([]));
        internal List<bool> RevocationRequests { get; } = [];
        internal bool Disposed { get; private set; }

        public Task<TelegramLoginReply> SendCodeAsync(string phone) => Task.FromResult(initial);
        public Task<TelegramLoginReply> ResendCodeAsync() => Task.FromResult(initial);
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => SubmitCode();
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => SubmitPassword();
        public Task<TelegramLoginReply> VerifyAsync() => Verify();
        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish) => Discover(publish);
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin)
        {
            RevocationRequests.Add(unconfirmedLogin);
            return Revoke?.Invoke(unconfirmedLogin) ?? Task.FromResult(Revocations.Dequeue());
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-account-commands-");

        internal Fixture()
        {
            Archive = SqliteArchiveDatabase.Open(_root.FullName, new ArchiveIdentity("0123456789abcdef0123456789abcdef"), create: true);
            Assert.IsTrue(Archive.TrySaveTelegramRegistration(1, null, Guid.NewGuid()));
        }

        internal IArchiveMetadata Archive { get; }

        internal long Scalar(string sql)
            => (long)Command(sql, command => command.ExecuteScalar())!;

        internal void Execute(string sql) => Command(sql, command => command.ExecuteNonQuery());

        private object? Command(string sql, Func<SqliteCommand, object?> execute)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_root.FullName, "archive.sqlite3"), Mode = SqliteOpenMode.ReadWrite, Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return execute(command);
        }

        public void Dispose()
        {
            Archive.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
