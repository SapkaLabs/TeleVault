using Microsoft.VisualStudio.TestTools.UnitTesting;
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
            await owner.BeginAsync(second.Scope, "+15550100002");
            var waiting = await owner.BeginAsync(first.Scope, "+15550100001");
            Guid attempt = waiting.Authorization.Attempt!.Value;
            var signIn = owner.AdvanceAsync(first.Scope, attempt, new TelegramLoginAction.Code("12345"));
            await submitted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var cancel = owner.AdvanceAsync(first.Scope, attempt, new TelegramLoginAction.Cancel());
            Assert.IsInstanceOfType<TelegramAccountPhase.Revoking>(fixture.Archive.ReadTelegramAccount(first.Scope)?.Authorization.Phase);
            Assert.ThrowsExactly<KeyNotFoundException>(() => owner.AdvanceAsync(first.Scope, attempt, new TelegramLoginAction.Cancel()));

            late.SetResult(new Authorized(100));
            Assert.IsInstanceOfType<TelegramAccountPhase.Revoking>((await signIn).Authorization.Phase);
            var stillRevoking = (TelegramAccountPhase.Revoking)(await cancel).Authorization.Phase;
            Assert.AreEqual(TelegramLoginProblem.RevocationUnconfirmed, stillRevoking.Problem?.Kind);
            Assert.IsNull(fixture.Archive.ReadTelegramAccount(first.Scope)?.Authorization.TelegramUser);
            Assert.AreEqual(200L, fixture.Archive.ReadTelegramAccount(second.Scope)?.Authorization.TelegramUser);

            var disconnected = await owner.ControlAsync(first.Scope, TelegramAccountControl.RetryRevocation);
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
            var waiting = await owner.BeginAsync(account.Scope, "+15550100001");
            Guid attempt = waiting.Authorization.Attempt!.Value;
            Assert.ThrowsExactly<ArgumentException>(() => owner.AdvanceAsync(account.Scope, attempt, new TelegramLoginAction.Code("no")));
            var failed = await owner.AdvanceAsync(account.Scope, attempt, new TelegramLoginAction.Code("12345"));
            Assert.AreEqual(TelegramLoginProblem.InvalidCode, ((TelegramAccountPhase.Code)failed.Authorization.Phase).Problem?.Kind);
            await owner.AdvanceAsync(account.Scope, attempt, new TelegramLoginAction.Resend());
            var password = await owner.AdvanceAsync(account.Scope, attempt, new TelegramLoginAction.Code("12345"));
            Assert.IsInstanceOfType<TelegramAccountPhase.Password>(password.Authorization.Phase);
            var wrong = await owner.AdvanceAsync(account.Scope, attempt, new TelegramLoginAction.Password("synthetic wrong"));
            Assert.AreEqual(TelegramLoginProblem.WrongPassword, ((TelegramAccountPhase.Password)wrong.Authorization.Phase).Problem?.Kind);
            await owner.AdvanceAsync(account.Scope, attempt, new TelegramLoginAction.Password("synthetic correct"));
            await owner.ControlAsync(account.Scope, TelegramAccountControl.Pause);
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
        var waiting = await first.BeginAsync(account.Scope, "+15550100001");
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
            var signedIn = await second.AdvanceAsync(account.Scope, waiting.Authorization.Attempt!.Value,
                new TelegramLoginAction.Code("123456"));
            Assert.AreEqual(new TelegramAccountPhase.Connected(false), signedIn.Authorization.Phase);
            Assert.AreEqual(101L, signedIn.Authorization.TelegramUser);
        }
        finally
        {
            await second.StopAsync(CancellationToken.None);
        }
    }

    private sealed class SyntheticClient(TelegramLoginReply initial) : ITelegramAccountClient
    {
        internal Func<Task<TelegramLoginReply>> SubmitCode { get; init; } = () => Task.FromResult(initial);
        internal Func<Task<TelegramLoginReply>> SubmitPassword { get; init; } = () => Task.FromResult(initial);
        internal Func<Task<TelegramLoginReply>> Verify { get; init; } = () => Task.FromResult(initial);
        internal Queue<TelegramLoginReply> Revocations { get; init; } = new([new Revoked()]);
        internal List<bool> RevocationRequests { get; } = [];
        internal bool Disposed { get; private set; }

        public Task<TelegramLoginReply> SendCodeAsync(string phone) => Task.FromResult(initial);
        public Task<TelegramLoginReply> ResendCodeAsync() => Task.FromResult(initial);
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => SubmitCode();
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => SubmitPassword();
        public Task<TelegramLoginReply> VerifyAsync() => Verify();
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin)
        {
            RevocationRequests.Add(unconfirmedLogin);
            return Task.FromResult(Revocations.Dequeue());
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
            Archive = SqliteArchiveMetadata.Open(_root.FullName, new ArchiveIdentity("0123456789abcdef0123456789abcdef"), create: true);
            Assert.IsTrue(Archive.TrySaveTelegramRegistration(1, null, Guid.NewGuid()));
        }

        internal SqliteArchiveMetadata Archive { get; }

        public void Dispose()
        {
            Archive.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
