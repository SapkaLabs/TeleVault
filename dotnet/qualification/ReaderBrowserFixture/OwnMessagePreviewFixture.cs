using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    private static readonly TelegramPeer CleanupSupergroup = new(TelegramPeerKind.Channel, 558);
    private static readonly TelegramPeer CleanupChannel = new(TelegramPeerKind.Channel, 559);
    private static readonly TelegramPeer CleanupDirectChat = new(TelegramPeerKind.User, 560);
    private static readonly TelegramPeer CleanupUnbackedChat = new(TelegramPeerKind.Group, 561);

    private sealed class PreviewClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddDays(4);
    }

    private static void SeedOwnMessagePreview(IArchiveMetadata archive)
    {
        const long workspace = 1;
        if (archive.ReadTelegramSetup(workspace).Accounts.Count != 0)
            return;

        var registration = Guid.NewGuid();
        var account = archive.CreateTelegramAccount(workspace, "Preview fixture");
        if (!archive.TrySaveTelegramRegistration(workspace, null, registration) ||
            archive.TrySaveTelegramAuthorization(account, account.Authorization with
            {
                Generation = 1, TelegramUser = 700 + account.Scope.AccountId, Registration = registration,
                Phase = new TelegramAccountPhase.Connected(false),
            }) is not { } connected)
            throw new InvalidOperationException("Could not seed the synthetic Telegram account.");

        var peer = new TelegramPeer(TelegramPeerKind.Group, 555);
        var authority = archive.ReadTelegramLivePlan(connected.Scope)!.Authority;
        var formerGroup = new TelegramPeer(TelegramPeerKind.Group, 557);
        if (!archive.TryPublishTelegramDiscovery(authority,
            [new(peer, "Sketchbook"), new(formerGroup, "Former group"), new(CleanupSupergroup, "Cleanup supergroup", Broadcast: false),
             new(CleanupChannel, "Cleanup channel", Broadcast: true), new(CleanupDirectChat, "Cleanup direct chat"), new(CleanupUnbackedChat, "Unbacked cleanup group")]))
            throw new InvalidOperationException("Could not seed the synthetic group.");
        var selection = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats
            .Where(chat => chat.Peer != CleanupUnbackedChat)
            .Select(chat => new TelegramSelectionEdit(chat.Id, true)).ToArray();
        if (archive.TrySetTelegramSelection(account.Scope, 0, selection) is null)
            throw new InvalidOperationException("Could not select the synthetic group.");

        authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
        var message = new MessageObservation(peer, 17, new(0, 11), [11],
            new PresentMessage("Retained fixture message", [], SentAt: 259200, Sender: new(TelegramPeerKind.User, 730)),
            new CapturedGroupProfile("Synthetic group author", "fixture_author"));
        var supergroupMessage = message with { Peer = CleanupSupergroup, Transition = new(558, 11) };
        var channelMessage = message with { Peer = CleanupChannel, Transition = new(559, 11), SenderProfile = null };
        var directMessage = message with { Peer = CleanupDirectChat, SenderProfile = null };
        var roster = new GroupRosterObservation(peer, GroupRosterCoverage.Partial,
            [new GroupRosterMember(731, new("Synthetic roster member", null))]);
        if (archive.CommitLive(new(authority, 0, Guid.NewGuid(), null, [message, supergroupMessage, channelMessage, directMessage, roster])) != CaptureCommit.Committed)
            throw new InvalidOperationException("Could not prepare the preview fixture.");
    }

    private sealed partial class SyntheticSource
    {
        private readonly HashSet<(TelegramPeer Peer, int Id)> _cleanupRemoved = [];

        private static bool CanCleanUp(TelegramPeer peer) =>
            peer == Group || peer == CleanupSupergroup || peer == CleanupChannel || peer == CleanupDirectChat ||
            peer == CleanupUnbackedChat;

        public async Task<OwnMessageSourcePreview> PreviewOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
            ImmutableArray<byte> protectedPeers, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
        {
            if (!CanCleanUp(peer) || user != 700 + account)
                return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed);

            if (window.From == 259202)
                return new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.TryAgainLater, DateTimeOffset.UtcNow.AddMinutes(2));

            OwnMessageCandidate[] fixture =
            [
                new(18, 259201, [12], []),
                new(17, 259200, [11], []),
            ];
            var matches = fixture.Where(item => !_cleanupRemoved.Contains((peer, item.Id)) &&
                item.SentAt >= (window.From ?? long.MinValue) && item.SentAt < window.Before).ToArray();
            if (report is not null)
            {
                report(new(3, 0, DateTimeOffset.UtcNow.AddSeconds(1)));
                await Task.Delay(TimeSpan.FromMilliseconds(750), cancellation);
                report(new(7, matches.Length));
            }
            return new OwnMessageSourcePreview.Read(matches, peer == CleanupSupergroup
                ? OwnMessageCoverage.AccessibleHistory : OwnMessageCoverage.Interrupted);
        }

        public Task<OwnMessageBatchRead> InspectOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
            IReadOnlyList<int> ids, ImmutableArray<byte> protectedPeers, CancellationToken cancellation) =>
            Task.FromResult(new OwnMessageBatchRead(CanCleanUp(peer) && user == 700 + account,
                ids.ToDictionary(id => id, id => _cleanupRemoved.Contains((peer, id)) ? OwnMessagePresence.Absent
                    : id is 17 or 18 ? OwnMessagePresence.Eligible : OwnMessagePresence.OtherMessage)));

        public async Task<OwnMessageBatchSend> RemoveOwnMessagesAsync(TelegramPeer peer, IReadOnlyList<int> ids,
            ImmutableArray<byte> protectedPeers, CancellationToken cancellation)
        {
            if (!CanCleanUp(peer) || ids.Any(id => id is not (17 or 18)))
                throw new InvalidDataException("Out-of-scope fixture removal was attempted.");
            await Task.Delay(650, cancellation);
            foreach (int id in ids)
                _cleanupRemoved.Add((peer, id));
            return new(OwnMessageCleanupIssue.Unverified);
        }
    }
}
