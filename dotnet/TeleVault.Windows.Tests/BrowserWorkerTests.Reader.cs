using TeleVault.Application;
using TeleVault.Platform.Windows;
using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class BrowserWorkerTests
{
    [TestMethod]
    public async Task ReaderWireContractKeepsOverlappingAccountHistorySearchAndOriginalsScoped()
    {
        using var scratch = new ReaderTestDirectory();
        var profile = new WindowsArchiveProfile(Path.Combine(scratch.Path, "profile"), new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        WindowsArchiveProfile.MountedArchive? mounted = null;
        await using var host = new ArchiveWorkerHost(services =>
        {
            profile.RegisterArchive(services);
            profile.RegisterBrowser(services, scratch.Path);
            services.AddHostedService(provider => new ReplayRecorder(() =>
                mounted = provider.GetRequiredService<WindowsArchiveProfile.MountedArchive>()));
        });
        await host.StartAsync();
        var archive = mounted!.Metadata;
        Guid registration = Guid.NewGuid();
        Assert.IsTrue(archive.TrySaveTelegramRegistration(1, null, registration));

        var (cedar, cedarChat, peer) = SeedReaderChat(archive, registration, "Synthetic Cedar", 101);
        var (pine, pineChat, _) = SeedReaderChat(archive, registration, "Synthetic Pine", 102);
        byte[] png = new byte[MediaChunk.MaximumLength + 12];
        byte[] signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        signature.CopyTo(png, 0);
        byte[] acrossBoundary = [1, 2, 3, 4, 5, 6];
        int boundary = MediaChunk.MaximumLength - 2;
        acrossBoundary.CopyTo(png, boundary);
        var original = new CapturedMedia(CapturedMediaKind.Document, 303, "application/octet-stream", "Synthetic.png", png.Length, [1]);
        RecordReaderMessage(archive, cedar, peer, 0, 2, new PresentMessage("pebble from cedar", [original], SentAt: 1700000100));
        RecordReaderMessage(archive, pine, peer, 0, 2, new PresentMessage("pebble from pine", []));
        RecordReaderMessage(archive, pine, peer, 1, 3, new PresentMessage("pebble changed in pine", [], EditedAt: 1700000200));
        RecordReaderMessage(archive, pine, peer, 2, 4, new DeletedMessage());

        var downloader = new ArchiveMediaDownloader(archive, mounted.BinaryStore);
        var mediaSource = new ReaderOriginalSource(png);
        for (int step = 0; step < 7; step++)
            Assert.IsTrue(await downloader.DownloadAsync(AccessAdmission.ResolveRuntime(cedar), cedar, mediaSource));
        long media = archive.ReadArchiveJobs(1, cedar.Scope.AccountId, 0).Single(row => row.Kind == ArchiveJobKind.Media).Original!.Id;

        Uri launch = (await host.MintBrowserLaunchAsync())!;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        Task<HttpResponseMessage> Send(HttpMethod method, string path, string? bearer = null, object? body = null, string? range = null,
            string? ifRange = null) => SendAsync(http, launch, IPAddress.Loopback, method, path, bearer, body, range: range, ifRange: ifRange);
        using var exchange = await ApproveTabAsync(host, http, launch, IPAddress.Loopback);
        var grant = await ReadJsonAsync(exchange);
        string bearer = grant.GetProperty("bearer").GetString()!;
        string cedarPath = $"/api/v1/reader/accounts/{cedar.Scope.AccountId}/chats/{cedarChat}";
        string pinePath = $"/api/v1/reader/accounts/{pine.Scope.AccountId}/chats/{pineChat}";

        using var overview = await Send(HttpMethod.Get, "/api/v1/archive", bearer);
        var snapshot = await ReadJsonAsync(overview);
        Assert.AreEqual(2, snapshot.GetProperty("chats").GetArrayLength());
        Assert.AreEqual(archive.ReadArchiveCursor(1).Sequence, snapshot.GetProperty("cursor").GetProperty("sequence").GetInt64());
        Assert.AreEqual("group", snapshot.GetProperty("chats")[0].GetProperty("peer_kind").GetString());

        using var cedarTimeline = await Send(HttpMethod.Post, cedarPath, bearer, new { page = "latest" });
        var timeline = await ReadJsonAsync(cedarTimeline);
        var row = timeline.GetProperty("rows")[0];
        Assert.AreEqual("pebble from cedar", row.GetProperty("text").GetString());
        Assert.AreEqual("image/png", row.GetProperty("media")[0].GetProperty("preview").GetString());
        Assert.AreEqual("available", row.GetProperty("media")[0].GetProperty("state").GetString());
        using var around = await Send(HttpMethod.Post, cedarPath, bearer, new { page = "around", anchor = new { chat = cedarChat, message = 17 } });
        Assert.AreEqual(row.GetProperty("observation").GetInt64(), (await ReadJsonAsync(around)).GetProperty("rows")[0].GetProperty("observation").GetInt64());

        const string latest = """{"page":"latest"}""";
        using var atBodyLimit = await Send(HttpMethod.Post, cedarPath, bearer,
            new StringContent(latest.PadRight(1024), Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.OK, atBodyLimit.StatusCode);
        using var overBodyLimit = await Send(HttpMethod.Post, cedarPath, bearer,
            new StringContent(latest.PadRight(1025), Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, overBodyLimit.StatusCode);
        Assert.IsTrue(overBodyLimit.Headers.ConnectionClose);

        using var pineTimeline = await Send(HttpMethod.Post, pinePath, bearer, new { page = "latest" });
        Assert.IsTrue((await ReadJsonAsync(pineTimeline)).GetProperty("rows")[0].GetProperty("deleted").GetBoolean());
        using var history = await Send(HttpMethod.Get, pinePath + "/messages/17/history", bearer);
        var revisions = (await ReadJsonAsync(history)).GetProperty("revisions");
        Assert.AreEqual(3, revisions.GetArrayLength());
        Assert.AreEqual("pebble from pine", revisions[0].GetProperty("text").GetString());
        Assert.AreEqual("pebble changed in pine", revisions[1].GetProperty("text").GetString());
        using var retained = await Send(HttpMethod.Get, pinePath + "/messages/17/retained", bearer);
        Assert.AreEqual("pebble changed in pine", (await ReadJsonAsync(retained)).GetProperty("revisions")[0].GetProperty("text").GetString());

        using var search = await Send(HttpMethod.Post, $"/api/v1/reader/accounts/{cedar.Scope.AccountId}/search", bearer, new { text = "pebble" });
        var hits = (await ReadJsonAsync(search)).GetProperty("messages");
        Assert.AreEqual(1, hits.GetArrayLength());
        Assert.AreEqual("pebble from cedar", hits[0].GetProperty("text").GetString());
        using var wrongSearch = await Send(HttpMethod.Post, $"/api/v1/reader/accounts/{cedar.Scope.AccountId}/search", bearer, new { text = "pine" });
        Assert.AreEqual(0, (await ReadJsonAsync(wrongSearch)).GetProperty("message_count").GetInt32());

        using var preference = await Send(HttpMethod.Put, "/api/v1/reader/preferences", bearer,
            new { kind = "theme", theme = "dark", expected_revision = 0 });
        Assert.AreEqual("dark", (await ReadJsonAsync(preference)).GetProperty("theme").GetString());
        using var stale = await Send(HttpMethod.Put, "/api/v1/reader/preferences", bearer,
            new { kind = "theme", theme = "light", expected_revision = 0 });
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);

        string originalPath = $"/api/v1/accounts/{cedar.Scope.AccountId}/media/{media}";
        using var foreign = await Send(HttpMethod.Get, $"/api/v1/accounts/{pine.Scope.AccountId}/media/{media}", bearer);
        Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
        using var partial = await Send(HttpMethod.Get, originalPath + "?preview=1", bearer, range: "bytes=1-4");
        Assert.AreEqual(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.AreEqual($"bytes 1-4/{png.Length}", partial.Content.Headers.ContentRange?.ToString());
        Assert.AreEqual("image/png", partial.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(png[1..5], await partial.Content.ReadAsByteArrayAsync());
        using var across = await Send(HttpMethod.Get, originalPath, bearer, range: $"bytes={boundary}-{boundary + 5}");
        Assert.AreEqual(HttpStatusCode.PartialContent, across.StatusCode);
        CollectionAssert.AreEqual(acrossBoundary, await across.Content.ReadAsByteArrayAsync());
        using var invalid = await Send(HttpMethod.Get, originalPath, bearer, range: "bytes=0-1,4-5");
        Assert.AreEqual(HttpStatusCode.RequestedRangeNotSatisfiable, invalid.StatusCode);
        using var fallback = await Send(HttpMethod.Get, originalPath, bearer, range: "bytes=-4", ifRange: "\"other\"");
        Assert.AreEqual(HttpStatusCode.OK, fallback.StatusCode);
        Assert.AreEqual("attachment", fallback.Content.Headers.ContentDisposition?.DispositionType);
        Assert.AreEqual("Synthetic.png", fallback.Content.Headers.ContentDisposition?.FileNameStar);
        CollectionAssert.AreEqual(png, await fallback.Content.ReadAsByteArrayAsync());
        using var head = await Send(HttpMethod.Head, originalPath, bearer, range: "bytes=-2");
        Assert.AreEqual(HttpStatusCode.PartialContent, head.StatusCode);
        Assert.AreEqual(2L, head.Content.Headers.ContentLength);
        Assert.IsEmpty(await head.Content.ReadAsByteArrayAsync());
        using var selection = await Send(HttpMethod.Put, $"/api/v1/accounts/{cedar.Scope.AccountId}/chats/{cedarChat}/selection",
            bearer, new { selected = false, expected_revision = 1 });
        Assert.AreEqual(2L, (await ReadJsonAsync(selection)).GetProperty("desired").GetInt64());
        using var afterSelection = await Send(HttpMethod.Get, "/api/v1/archive", bearer);
        var selections = (await ReadJsonAsync(afterSelection)).GetProperty("chats").EnumerateArray();
        Assert.IsFalse(selections.Single(item => item.GetProperty("account").GetInt64() == cedar.Scope.AccountId).GetProperty("selected").GetBoolean());
        Assert.IsTrue(selections.Single(item => item.GetProperty("account").GetInt64() == pine.Scope.AccountId).GetProperty("selected").GetBoolean());
        using var revoke = await Send(HttpMethod.Delete, "/api/v1/access", bearer);
        Assert.AreEqual(HttpStatusCode.NoContent, revoke.StatusCode);
        using var revoked = await Send(HttpMethod.Get, originalPath, bearer);
        Assert.AreEqual(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, response.RequestMessage?.RequestUri?.AbsolutePath);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static (LiveCaptureAuthority Authority, long Chat, TelegramPeer Peer) SeedReaderChat(
        IArchiveMetadata archive, Guid registration, string name, long user)
    {
        var account = archive.CreateTelegramAccount(1, name);
        archive.TrySaveTelegramAuthorization(account, account.Authorization with
        {
            Generation = 1, Registration = registration, TelegramUser = user, Phase = new TelegramAccountPhase.Connected(false),
        });
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var authority = archive.ReadTelegramLivePlan(account.Scope)!.Authority;
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new DiscoveredTelegramChat(peer, "Synthetic Group")]));
        var chat = archive.ReadTelegramCatalog(account.Scope, 0, "").Chats.Single();
        Assert.IsNotNull(archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]));
        return (archive.ReadTelegramLivePlan(account.Scope)!.Authority, chat.Id, peer);
    }

    private static void RecordReaderMessage(IArchiveMetadata archive, LiveCaptureAuthority authority, TelegramPeer source, long previous,
        int position, CapturedMessageState message)
    {
        var input = new MessageObservation(source, 17, new SourceTransition(0, position),
            ImmutableArray.Create((byte)position), message);
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(new LiveCaptureBatch(authority, previous, Guid.NewGuid(), null, [input])));
    }

    private sealed class ReaderOriginalSource(byte[] bytes) : ITelegramOriginalSource
    {
        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            int start = checked((int)offset);
            int stop = Math.Min(bytes.Length, start + MediaChunk.MaximumLength);
            return Task.FromResult(new TelegramOriginalChunk(bytes[start..stop], stop == bytes.Length, [1]));
        }
    }

    private sealed class ReaderTestDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-reader-contract-");
        internal string Path => _root.FullName;
        public void Dispose() => _root.Delete(recursive: true);
    }
}
