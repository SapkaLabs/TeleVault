using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public async Task OwnMessagePreviewEndpointReturnsOnlyTheCountAndLeavesArchiveUntouched()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var anchor = new ReaderAnchor(chat, Message);
        var revision = fixture.CaptureUnfetchedAttachment();
        var foreignPeer = new TelegramPeer(TelegramPeerKind.Group, 791);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(fixture.Second, [new(foreignPeer, "Synthetic foreign group")]));
        long foreignChat = archive.ReadTelegramCatalog(fixture.Second.Scope, 0, "").Chats.Single(item => item.Peer == foreignPeer).Id;
        var cursor = archive.ReadArchiveCursor(scope.WorkspaceId);
        var original = archive.ReadReaderHistory(scope, anchor, null).Revisions.Single();
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var source = new PreviewSource(clock.GetUtcNow().ToUnixTimeSeconds());
        var accounts = new TelegramAccounts(archive, (owner, _) =>
        {
            Assert.AreEqual(scope, owner.Account);
            return source;
        });
        var operations = new OwnMessagePreviewOperations(archive, null!, accounts, clock);
        var browser = new BrowserWorker(fixture.Root, (app, access) => app.MapOwnMessagePreview(access, operations),
            archive.ReadWorkspaceAccess, fixture.ConfigureAdministrator, () => null, McpFixtureOrigin.Host, 0);
        await browser.StartAsync(CancellationToken.None);
        try
        {
            var launch = browser.MintLaunch()!;
            using var client = new HttpClient { BaseAddress = launch };
            client.DefaultRequestHeaders.Add("Origin", launch.GetLeftPart(UriPartial.Authority));
            string route = $"/api/v1/reader/accounts/{scope.AccountId}/chats/{chat}/own-message-preview";
            using var anonymous = await client.PostAsJsonAsync(route, new { kind = "all" });
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var login = await client.PostAsJsonAsync("/api/v1/access/login", new { password = ArchiveFixture.ExportPassword });
            login.EnsureSuccessStatusCode();
            var grant = await login.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", grant.GetProperty("bearer").GetString());
            using var invalid = await client.PostAsJsonAsync(route, new { kind = "now", from = "2025-05-01T11:00:00" });
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var wrongScope = await client.PostAsJsonAsync(
                $"/api/v1/reader/accounts/{scope.AccountId}/chats/{foreignChat}/own-message-preview", new { kind = "all" });
            Assert.AreEqual(HttpStatusCode.NotFound, wrongScope.StatusCode);
            Assert.AreEqual(0, source.Reads);

            using var response = await client.PostAsJsonAsync(route, new { kind = "all" });
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual("results", result.GetProperty("kind").GetString());
            Assert.AreEqual(chat, result.GetProperty("group").GetProperty("id").GetInt64());
            Assert.AreEqual(scope.AccountId, result.GetProperty("account").GetProperty("id").GetInt64());
            Assert.AreEqual("interrupted", result.GetProperty("coverage").GetString());
            Assert.AreEqual("try_again_later", result.GetProperty("problem").GetString());
            Assert.AreEqual(3, result.GetProperty("count").GetInt32());
            Assert.AreEqual(JsonValueKind.Null, result.GetProperty("backups").ValueKind);
            Assert.IsFalse(result.TryGetProperty("messages", out _));
            Assert.AreEqual(1, source.Reads);

            source.Member = false;
            using var left = await client.PostAsJsonAsync(route, new { kind = "all" });
            left.EnsureSuccessStatusCode();
            var unavailable = await left.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual("membership_unconfirmed", unavailable.GetProperty("problem").GetString());
            Assert.IsFalse(unavailable.TryGetProperty("count", out _));

            source.Member = true;
            var retryAt = DateTimeOffset.UtcNow.AddMinutes(2);
            source.RetryAt = retryAt;
            using var limited = await client.PostAsJsonAsync(route, new { kind = "all" });
            limited.EnsureSuccessStatusCode();
            var partial = await limited.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual(3, partial.GetProperty("count").GetInt32());
            Assert.AreEqual(retryAt, partial.GetProperty("retry_at").GetDateTimeOffset());

            using var early = await client.PostAsJsonAsync(route, new { kind = "all" });
            early.EnsureSuccessStatusCode();
            var blocked = await early.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual("unavailable", blocked.GetProperty("kind").GetString());
            Assert.AreEqual(retryAt, blocked.GetProperty("retry_at").GetDateTimeOffset());
            Assert.AreEqual(3, source.Reads, "A new Viewer request must respect the pending Telegram wait.");
            Assert.AreEqual(cursor, archive.ReadArchiveCursor(scope.WorkspaceId));
            var retained = archive.ReadReaderHistory(scope, anchor, null).Revisions.Single();
            Assert.AreEqual(original.Id, retained.Id);
            Assert.AreEqual(original.Text, retained.Text);
            Assert.AreEqual(revision.Value, archive.ReadReaderHistory(scope, new(chat, 18), null).Revisions.Single().Media.Single().Id);
        }
        finally
        {
            await browser.StopAsync(CancellationToken.None);
            await accounts.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task OwnMessageCleanupChecksTheMatchingRevisionAndPreservesVerifiedMediaAfterMembershipLoss()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var anchor = new ReaderAnchor(chat, 19);
        var (store, media, bytes) = fixture.CaptureOfflineExportFixture();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        long cutoff = clock.GetUtcNow().ToUnixTimeSeconds();
        var candidate = new OwnMessageCandidate(19, cutoff - 5, [3], [0]);
        var source = new PreviewSource(cutoff) { Candidates = [candidate], Interrupted = false };
        var accounts = new TelegramAccounts(archive, (_, _) => source);
        var operations = new OwnMessagePreviewOperations(archive, store, accounts, clock);

        try
        {
            Assert.AreEqual(OwnMessageBackupStatus.BackedUp, await Status());

            store.Missing = true;
            Assert.AreEqual(OwnMessageBackupStatus.Incomplete, await Status());
            store.Missing = false;
            Assert.AreEqual(OwnMessageBackupStatus.BackedUp, await Status());

            const string editedText = "Synthetic edited revision";
            var edited = candidate with { Fingerprint = [50], OriginalPositions = [] };
            source.Candidates = [edited];
            Assert.AreEqual(OwnMessageBackupStatus.Incomplete, await Status());

            var authority = archive.ReadTelegramLivePlan(scope)!.Authority;
            fixture.CommitFixtures([new MessageObservation(new(TelegramPeerKind.Group, 99), 19, new(0, 7),
                [50], new PresentMessage(editedText, [], SentAt: candidate.SentAt, EditedAt: cutoff - 1))], authority, previousReceipt: 3);
            Assert.AreEqual(OwnMessageBackupStatus.BackedUp, await Status());
            var cursor = archive.ReadArchiveCursor(scope.WorkspaceId);

            source.Member = false;
            var refusal = Assert.IsInstanceOfType<OwnMessagePreviewResponse.Unavailable>(await Preview());
            Assert.AreEqual(OwnMessagePreviewProblem.MembershipUnconfirmed, refusal.Problem);
            Assert.AreEqual(cursor, archive.ReadArchiveCursor(scope.WorkspaceId));

            var retained = fixture.Reader.History(principal, scope, anchor, null).Revisions;
            Assert.HasCount(2, retained);
            Assert.AreEqual("<script> printed text", retained[0].Text);
            Assert.AreEqual(media.Value, retained[0].Media.Single().Id);
            Assert.AreEqual(editedText, retained[1].Text);

            var originals = fixture.MapOriginals(store);
            var reference = originals.Locate(principal, scope, media, anchor);
            Assert.IsNotNull(reference);
            using var opened = originals.Open(principal, reference);
            var copy = new byte[bytes.Length];
            opened.ReadBlock(principal, 0, copy);
            CollectionAssert.AreEqual(bytes, copy);
        }
        finally
        {
            await accounts.StopAsync(CancellationToken.None);
        }

        Task<OwnMessagePreviewResponse> Preview() => operations.PreviewAsync(principal, scope, chat,
            new OwnMessagePreviewSelection.All(), CancellationToken.None);

        async Task<OwnMessageBackupStatus> Status()
        {
            var result = Assert.IsInstanceOfType<OwnMessagePreviewResponse.Read>(await operations.PreviewAsync(principal, scope, chat,
                new OwnMessagePreviewSelection.All(), CancellationToken.None, cleanup: true));
            operations.AbandonCleanup(scope, chat, result.Cleanup!.Value);
            Assert.AreEqual(1, result.Count);
            Assert.IsNotNull(result.Backups);
            Assert.AreEqual(0, result.Backups.Missing);
            return result.Backups.Incomplete == 0 ? OwnMessageBackupStatus.BackedUp : OwnMessageBackupStatus.Incomplete;
        }
    }

    private sealed class PreviewSource(long cutoff) : ITelegramAccountClient, IOwnMessagePreviewSource
    {
        public int Reads { get; private set; }
        public bool Member { get; set; } = true;
        public bool Interrupted { get; init; } = true;
        public DateTimeOffset? RetryAt { get; set; }
        public IReadOnlyList<OwnMessageCandidate> Candidates { get; set; } =
        [
            new(17, cutoff - 1, [1], []),
            new(18, cutoff - 1, [2], [0]),
            new(19, cutoff - 1, [3], []),
        ];

        public Task<OwnMessageSourcePreview> PreviewOwnMessagesAsync(TelegramPeer peer, long user, OwnMessageWindow window,
            ImmutableArray<byte> protectedPeers, CancellationToken cancellation, Action<OwnMessageDiscoveryProgress>? report)
        {
            Reads++;
            Assert.AreEqual(new TelegramPeer(TelegramPeerKind.Group, 99), peer);
            Assert.AreEqual(101L, user);
            Assert.AreEqual(cutoff, window.Before);
            if (Member)
                report?.Invoke(new(Candidates.Count + 1, Candidates.Count));
            return Task.FromResult<OwnMessageSourcePreview>(Member
                ? new OwnMessageSourcePreview.Read(Candidates, Interrupted ? OwnMessageCoverage.Interrupted : OwnMessageCoverage.AccessibleHistory,
                    Interrupted ? OwnMessagePreviewProblem.TryAgainLater : null, RetryAt)
                : new OwnMessageSourcePreview.Unavailable(OwnMessagePreviewProblem.MembershipUnconfirmed));
        }

        public Task<TelegramLoginReply> SendCodeAsync(string phone) => throw new AssertFailedException("Unexpected login.");
        public Task<TelegramLoginReply> ResendCodeAsync() => throw new AssertFailedException("Unexpected login.");
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => throw new AssertFailedException("Unexpected login.");
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => throw new AssertFailedException("Unexpected login.");
        public Task<TelegramLoginReply> VerifyAsync() => throw new AssertFailedException("Unexpected login.");
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => throw new AssertFailedException("Unexpected Telegram change.");
        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish) =>
            throw new AssertFailedException("Unexpected Telegram discovery.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
