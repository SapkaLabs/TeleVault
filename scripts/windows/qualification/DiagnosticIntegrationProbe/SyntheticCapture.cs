using System.Collections.Immutable;
using System.Security.Cryptography;
using TeleVault.Worker;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

internal static class SyntheticCapture
{
    private const string ArchiveIdentityValue = "9b657344cde19a92ee1bc10ac6784a84";
    private const string AccountName = "synthetic-diagnostic-account-canary";
    private const string ChatName = "synthetic-diagnostic-chat-canary";
    private const string MessageBody = "synthetic-diagnostic-original-body-canary";
    private const string Credentials = "synthetic-diagnostic-auth-material-canary";
    private const string Phone = "+15550109874";
    private const string Url = "https://example.invalid/synthetic-diagnostic-grant-canary";
    private const long SyntheticUserId = 88_982_603_903L;
    private const int SyntheticMessageId = 1_392_034_715;
    private static readonly TelegramPeer Peer = new(TelegramPeerKind.Group, 67_172_154_921L);

    internal static IEnumerable<string> Canaries =>
        [ArchiveIdentityValue, AccountName, ChatName, MessageBody, Credentials, Phone, Url,
            SyntheticUserId.ToString(), SyntheticMessageId.ToString(), Peer.Id.ToString()];

    internal static async Task<int> RunAsync(string root, WorkerDiagnostics diagnostics)
    {
        string path = Path.Combine(root, "archive");
        Directory.CreateDirectory(path);
        using var archive = SqliteArchiveDatabase.Open(path, new ArchiveIdentity(ArchiveIdentityValue), create: true);
        var account = archive.CreateTelegramAccount(1, AccountName);
        if (!archive.TrySaveTelegramRegistration(1, null, Guid.NewGuid()))
            throw new InvalidOperationException("Could not prepare synthetic capture registration.");

        var access = new OwnerBrowserAccess(account.Scope.WorkspaceId, TimeProvider.System);
        string navigation = access.MintLaunchPath().Split('/')[^1];
        byte[] proof = RandomNumberGenerator.GetBytes(32);
        string code = access.CreateChallenge(navigation, Convert.ToHexStringLower(SHA256.HashData(proof)));
        if (!access.TryApprove(navigation, code) || access.Exchange(navigation, Convert.ToHexStringLower(proof)) is not { } grant)
            throw new InvalidOperationException("Could not approve the synthetic capture principal.");
        var principal = access.ResolvePrincipal(grant);
        var client = new FailingOnceClient();
        var owner = new TelegramAccounts(archive, (_, _) => client, diagnostics: diagnostics);
        try
        {
            await owner.BeginAsync(principal, account.Scope, Phone);
            await owner.DiscoverAsync(principal, account.Scope, restart: true);
            var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
            archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]);
            await owner.StartAsync(CancellationToken.None);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var cadence = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            while (await cadence.WaitForNextTickAsync(timeout.Token))
            {
                var resume = archive.ReadLiveResume(account.Scope);
                if (resume.Receipt >= 2 && TelegramReceiveCheckpoint.Read(resume.Position).Common.Pts == 21)
                    return checked((int)resume.Receipt);
            }
            throw new InvalidOperationException("Synthetic capture did not reach its expected checkpoint.");
        }
        finally { await owner.StopAsync(CancellationToken.None); }
    }

    private sealed class FailingOnceClient : ITelegramAccountClient, ITelegramLiveSource
    {
        private readonly TelegramCommonPosition _initial = new(20, 0, 1, DateTime.UnixEpoch.AddDays(1));
        private int _starts;

        public Task<TelegramCommonPosition> ReadCommonPositionAsync() =>
            Interlocked.Increment(ref _starts) == 1
                ? Task.FromException<TelegramCommonPosition>(new IOException($"{Credentials} {Url}"))
                : Task.FromResult(_initial);

        public Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved) =>
            Task.FromResult<TelegramDifferencePage<TelegramCommonPosition>>(saved.Pts == 20
                ? new(_initial with { Pts = 21 }, [new MessageObservation(Peer, SyntheticMessageId, new SourceTransition(0, 21),
                    [1], new PresentMessage(MessageBody, []))], false)
                : new(saved, [], false));

        public Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers) =>
            throw new InvalidOperationException("Synthetic capture has only a common stream.");

        public Task<TelegramLoginReply> VerifyAsync() => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Authorized(SyntheticUserId));
        public Task<TelegramLoginReply> SendCodeAsync(string phone) => VerifyAsync();
        public Task<TelegramLoginReply> ResendCodeAsync() => throw new NotSupportedException();
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => throw new NotSupportedException();
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => throw new NotSupportedException();
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => throw new NotSupportedException();
        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish) =>
            Task.FromResult(publish([new DiscoveredTelegramChat(Peer, ChatName)]));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
