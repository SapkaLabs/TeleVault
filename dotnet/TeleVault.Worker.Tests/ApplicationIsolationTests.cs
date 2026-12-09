using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Platform;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed partial class ApplicationIsolationTests
{
    private const long WorkspaceA = 1;
    private const long WorkspaceB = 2;
    private const long MissingWorkspace = 999;
    private const long Message = 17;

    [TestMethod]
    public async Task InstalledViewerReusesItsAuthenticatedOriginAcrossWorkerRuns()
    {
        using var fixture = new ArchiveFixture();
        var protector = new FixtureViewerProtector();
        var files = new FixtureArchiveFiles();
        var identity = fixture.Metadata.Identity;
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        const string host = "installed-viewer.localhost";
        var store = new ViewerCertificateStore(fixture.Root, identity, host, protector, files, clock);
        Assert.IsNull(store.Read());

        Assert.ThrowsExactly<InvalidOperationException>(() => store.Enroll(_ => throw new InvalidOperationException("Trust declined")));
        Assert.IsNull(store.Read());
        string? trusted = null;
        store.Enroll(publicCertificate =>
        {
            Assert.IsFalse(publicCertificate.HasPrivateKey);
            Assert.IsFalse(publicCertificate.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);
            trusted = publicCertificate.Thumbprint;
        });
        using var first = store.Read()!;
        using var second = new ViewerCertificateStore(fixture.Root, identity, host, protector, files, clock).Read()!;
        Assert.AreEqual(trusted, first.Thumbprint);
        Assert.AreEqual(trusted, second.Thumbprint);
        Assert.IsTrue(second.HasPrivateKey);
        Assert.IsTrue(second.MatchesHostname(host, allowWildcards: false, allowCommonName: false));
        Assert.IsNull(new ViewerCertificateStore(fixture.Root, identity, "another.localhost", protector, files, clock).Read());

        int port;
        using (var initial = new OwnerLoopback(host, 0, secure: true))
        {
            port = initial.Port;
            Assert.AreEqual($"https://{host}:{port}", initial.Origin);
            initial.SocketFor(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, initial.Port)).Listen(1);
            Assert.ThrowsExactly<IOException>(() => new OwnerLoopback(host, port, secure: true));
        }
        using (var resumed = new OwnerLoopback(host, port, secure: true))
            Assert.AreEqual($"https://{host}:{port}", resumed.Origin);

        using var publicCertificate = X509CertificateLoader.LoadCertificate(first.RawData);
        var trust = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
            VerificationTime = clock.GetUtcNow().UtcDateTime,
        };
        trust.CustomTrustStore.Add(publicCertificate);
        var clientBytes = new Pipe();
        var serverBytes = new Pipe();
        await using var server = new SslStream(new HandshakeStream(clientBytes.Reader, serverBytes.Writer));
        await using var client = new SslStream(new HandshakeStream(serverBytes.Reader, clientBytes.Writer));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Task.WhenAll(server.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = second }, deadline.Token),
            client.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host, CertificateChainPolicy = trust }, deadline.Token));
        Assert.IsTrue(client.IsAuthenticated && server.IsEncrypted);

        var afterExpiry = new ArchiveFixture.FixedClock(fixture.DashboardTime.AddYears(1).AddDays(1));
        var renewal = new ViewerCertificateStore(fixture.Root, identity, host, protector, files, afterExpiry);
        Assert.IsNull(renewal.Read());
        renewal.Enroll(_ => { });
        using var renewed = renewal.Read()!;
        Assert.IsTrue(renewed.MatchesHostname(host, allowWildcards: false, allowCommonName: false));
        Assert.AreNotEqual(first.Thumbprint, renewed.Thumbprint);
    }

    // Connect both TLS endpoints in memory without starting a host or changing Windows trust.
    private sealed class HandshakeStream(PipeReader reader, PipeWriter writer) : Stream
    {
        private readonly Stream _read = reader.AsStream();
        private readonly Stream _write = writer.AsStream();

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => _read.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => _write.Write(buffer, offset, count);
        public override void Flush() => _write.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _write.FlushAsync(cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _read.ReadAsync(buffer, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _write.WriteAsync(buffer, cancellationToken);
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _read.Dispose();
                _write.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class FixtureViewerProtector : ISecretProtector
    {
        private readonly Dictionary<Guid, (byte[] Payload, byte[] Binding)> _records = [];

        public byte[] Protect(byte[] payload, byte[] binding)
        {
            var key = Guid.NewGuid();
            _records.Add(key, (payload.ToArray(), binding.ToArray()));
            return key.ToByteArray();
        }

        public byte[] Unprotect(byte[] payload, byte[] binding)
        {
            var record = _records[new Guid(payload)];
            if (!record.Binding.AsSpan().SequenceEqual(binding))
                throw new CryptographicException("Wrong synthetic owner");
            return record.Payload.ToArray();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DirectViewerLinkSurvivesSignInAndRequiresTheRightAccountGrant(bool stable)
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureRichReplies();
        fixture.CaptureChatGroups();
        long forum = fixture.CaptureForum(captureBeforeDiscovery: true);
        fixture.CaptureForumPins();
        var originStore = new ViewerCertificateStore(fixture.Root, fixture.Metadata.Identity, McpFixtureOrigin.Host, new FixtureViewerProtector(),
            new FixtureArchiveFiles(), new ArchiveFixture.FixedClock(fixture.DashboardTime));
        if (stable)
            originStore.Enroll(_ => { });
        using var certificate = originStore.Read();
        using var binding = new OwnerLoopback(McpFixtureOrigin.Host, 0, secure: certificate is not null);
        var account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        var (unshared, unsharedChat) = fixture.Seed(WorkspaceA, 103, "Unshared Viewer");
        string link = $"/{account}/{chat}/messages/{Message}";
        const string shell = "<!doctype html><title>Synthetic Viewer</title>";
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "index.html"), shell);
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "manifest.webmanifest"), "{}");
        bool allowOther = false;
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime),
            (_, _) => new WorkspaceAccess(WorkspaceRole.Owner, 1, allowOther ? [account, unshared.Scope.AccountId] : [account]));
        var administrator = fixture.ConfigureAdministrator(access);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        });
        await using var app = builder.Build();
        app.UseRouting();
        app.MapBrowserAccess(access, administrator, binding, fixture.Root);
        app.MapArchiveReader(access, fixture.Reader);
        app.MapArchiveWork(access, fixture.Work);
        using var exports = new PreparedChatExports(fixture.ExportWriter(), fixture.Root);
        app.MapArchiveChatExports(access, exports);
        app.UseEndpoints(_ => { });
        var send = ((IApplicationBuilder)app).Build();

        string Timeline(long accountId, long chatId) => $"/api/v1/reader/accounts/{accountId}/chats/{chatId}";
        string Anchor(long chatId) => JsonSerializer.Serialize(new { page = "around", anchor = new { chat = chatId, message = Message } });
        string own = Timeline(account, chat);
        Assert.AreEqual((StatusCodes.Status200OK, shell), await RequestAsync(HttpMethods.Get, link));
        var manifest = await RequestAsync(HttpMethods.Get, "/manifest.webmanifest");
        Assert.AreEqual(stable ? StatusCodes.Status200OK : StatusCodes.Status404NotFound, manifest.Status);
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Post, own, Anchor(chat)));
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Get, $"{own}/history-counts"));

        const string signIn = "/api/v1/access/login";
        string credential = JsonSerializer.Serialize(new { password = ArchiveFixture.ExportPassword });
        if (stable)
            Assert.AreEqual(StatusCodes.Status403Forbidden, (await RequestAsync(HttpMethods.Post, signIn, credential, https: false)).Status);
        Assert.AreEqual(StatusCodes.Status403Forbidden, (await RequestAsync(HttpMethods.Post, signIn, credential,
            originHeader: "https://another.localhost")).Status);
        var login = await RequestAsync(HttpMethods.Post, signIn, credential);
        Assert.AreEqual(StatusCodes.Status200OK, login.Status);
        using var authorized = JsonDocument.Parse(login.Body);
        string grant = authorized.RootElement.GetProperty("bearer").GetString()!;
        const string themePath = "/api/v1/reader/preferences";
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await RequestAsync(HttpMethods.Get, themePath)).Status);
        AssertTheme(await RequestAsync(HttpMethods.Get, themePath, grant: grant), "system", 0);
        string[] themes = ["dark", "light", "system", "dark"];
        for (int revision = 0; revision < themes.Length; revision++)
        {
            string change = JsonSerializer.Serialize(new { kind = "theme", theme = themes[revision], expected_revision = revision });
            AssertTheme(await RequestAsync(HttpMethods.Put, themePath, change, grant), themes[revision], revision + 1);
        }
        Assert.AreEqual(StatusCodes.Status409Conflict, (await RequestAsync(HttpMethods.Put, themePath,
            """{"kind":"theme","theme":"light","expected_revision":1}""", grant)).Status);
        string copied = await IssueLink(own, Message);
        Assert.AreEqual(copied, await IssueLink(own, Message));
        string copiedShell = $"/message-links/{copied}";
        string copiedApi = $"/api/v1/reader/message-links/{copied}";
        Assert.AreEqual((StatusCodes.Status200OK, shell), await RequestAsync(HttpMethods.Get, copiedShell));
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Get, copiedApi));
        await AssertLink(copied, account, chat, Message, null);
        await AssertLink(await IssueLink(Timeline(account, forum), 19), account, forum, 19, 71);
        Assert.AreEqual((StatusCodes.Status404NotFound, ""),
            await RequestAsync(HttpMethods.Post, $"{own}/messages/999/link", grant: grant));
        string otherChat = Timeline(unshared.Scope.AccountId, unsharedChat);
        allowOther = true;
        string otherLink = await IssueLink(otherChat, Message);
        Assert.AreNotEqual(copied, otherLink);
        await AssertLink(otherLink, unshared.Scope.AccountId, unsharedChat, Message, null);
        allowOther = false;
        Assert.AreEqual((StatusCodes.Status404NotFound, ""),
            await RequestAsync(HttpMethods.Post, $"{otherChat}/messages/{Message}/link", grant: grant));
        Assert.AreEqual((StatusCodes.Status404NotFound, ""),
            await RequestAsync(HttpMethods.Get, $"/api/v1/reader/message-links/{otherLink}", grant: grant));
        Assert.AreEqual((StatusCodes.Status404NotFound, ""),
            await RequestAsync(HttpMethods.Get, $"/api/v1/reader/message-links/{Guid.NewGuid():N}", grant: grant));
        string galleryPath = $"{Timeline(account, forum)}/media";
        await AssertGallery("?topic=71", "visual", (19L, 71));
        await AssertGallery("?topic=1&category=audio&filter=general.ogg", "audio", (18L, 1));
        await AssertGallery("?topic=72", null);
        await AssertGallery("?topic=901", "visual", (19L, 71));
        await AssertGallery("?category=audio", "audio", (18L, 1));
        Assert.AreEqual(StatusCodes.Status400BadRequest, (await RequestAsync(HttpMethods.Get, $"{galleryPath}?topic=0", grant: grant)).Status);
        string pinPath = $"{Timeline(account, forum)}/pins";
        await AssertPins("?topic=71&current=true", 2, 1, [(20L, 71)]);
        await AssertPins("?topic=71&current=false", 2, 1, [(20L, 71), (19L, 71)]);
        await AssertPins("?topic=1&current=false", 1, 1, [(18L, 1)]);
        await AssertPins("?topic=73&current=false", 0, 0, []);
        await AssertPins("?topic=901&current=false", 5, 4, [(999L, null), (21L, 72), (20L, 71), (19L, 71), (18L, 1)]);
        Assert.AreEqual(StatusCodes.Status400BadRequest, (await RequestAsync(HttpMethods.Get, $"{pinPath}?topic=0", grant: grant)).Status);
        string workPath = $"/api/v1/work?account={account}&after=0&includeFinished=false";
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Get, workPath));
        var work = await RequestAsync(HttpMethods.Get, workPath, grant: grant);
        Assert.AreEqual(StatusCodes.Status200OK, work.Status);
        using var workJobs = JsonDocument.Parse(work.Body);
        Assert.IsGreaterThan(0, workJobs.RootElement.GetArrayLength());
        Assert.IsTrue(workJobs.RootElement.EnumerateArray().All(job => job.GetProperty("account").GetInt64() == account &&
            job.GetProperty("status").GetString() is not ("complete" or "cancelled")));
        Assert.AreEqual((StatusCodes.Status404NotFound, ""), await RequestAsync(HttpMethods.Get,
            $"/api/v1/work?account={unshared.Scope.AccountId}&includeFinished=true", grant: grant));
        const string statisticsPreferencePath = "/api/v1/reader/statistics-preference";
        Assert.AreEqual(StatusCodes.Status400BadRequest,
            (await RequestAsync(HttpMethods.Put, statisticsPreferencePath, "{\"refresh_minutes\":7}", grant)).Status);
        Assert.AreEqual(StatusCodes.Status204NoContent,
            (await RequestAsync(HttpMethods.Put, statisticsPreferencePath, "{\"refresh_minutes\":15}", grant)).Status);
        Assert.AreEqual(StatusCodes.Status204NoContent,
            (await RequestAsync(HttpMethods.Put, statisticsPreferencePath, "{\"hide_menu\":true}", grant)).Status);
        var preference = await RequestAsync(HttpMethods.Get, statisticsPreferencePath, grant: grant);
        Assert.AreEqual(StatusCodes.Status200OK, preference.Status);
        using var settings = JsonDocument.Parse(preference.Body);
        Assert.AreEqual(15, settings.RootElement.GetProperty("refresh_minutes").GetInt32());
        Assert.IsTrue(settings.RootElement.GetProperty("hide_menu").GetBoolean());

        string resolve = $"/api/v1/reader/accounts/{account}/telegram-message-link";
        string archivedLink = JsonSerializer.Serialize(new { link = "tg://resolve?domain=Studio_Proofs&post=17&single" });
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Post, resolve, archivedLink));
        var resolved = await RequestAsync(HttpMethods.Post, resolve, archivedLink, grant);
        Assert.AreEqual(StatusCodes.Status200OK, resolved.Status);
        using var linkTarget = JsonDocument.Parse(resolved.Body);
        Assert.AreEqual(chat, linkTarget.RootElement.GetProperty("chat").GetInt64());
        Assert.AreEqual(Message, linkTarget.RootElement.GetProperty("message").GetInt64());
        var absent = await RequestAsync(HttpMethods.Post, resolve, JsonSerializer.Serialize(new { link = "t.me/Studio_Proofs/999" }), grant);
        Assert.AreEqual((StatusCodes.Status404NotFound, ""), absent);
        Assert.AreEqual(absent, await RequestAsync(HttpMethods.Post,
            $"/api/v1/reader/accounts/{unshared.Scope.AccountId}/telegram-message-link", archivedLink, grant));
        Assert.AreEqual(StatusCodes.Status400BadRequest, (await RequestAsync(HttpMethods.Post, resolve,
            JsonSerializer.Serialize(new { link = "t.me/Studio_Proofs/17?comment=8" }), grant)).Status);
        foreach (var path in new[] { "/", $"/{account}", $"/{account}/{chat}", link })
            Assert.AreEqual((StatusCodes.Status200OK, shell), await RequestAsync(HttpMethods.Get, path, grant: grant));
        var timeline = await RequestAsync(HttpMethods.Post, own, Anchor(chat), grant);
        Assert.AreEqual(StatusCodes.Status200OK, timeline.Status);
        using var data = JsonDocument.Parse(timeline.Body);
        Assert.AreEqual(account, data.RootElement.GetProperty("account").GetInt64());
        Assert.AreEqual(chat, data.RootElement.GetProperty("chat").GetInt64());
        var oldest = data.RootElement.GetProperty("oldest");
        Assert.AreEqual(chat, oldest.GetProperty("chat").GetInt64());
        Assert.AreEqual(Message, oldest.GetProperty("message").GetInt64());
        Assert.IsTrue(data.RootElement.GetProperty("rows").EnumerateArray().Any(row =>
            row.GetProperty("anchor").GetProperty("message").GetInt64() == Message));

        var totals = await RequestAsync(HttpMethods.Get, $"{own}/history-counts", grant: grant);
        Assert.AreEqual(StatusCodes.Status200OK, totals.Status);
        using var counts = JsonDocument.Parse(totals.Body);
        Assert.AreEqual(2, counts.RootElement.GetProperty("edited").GetInt32());
        Assert.AreEqual(1, counts.RootElement.GetProperty("deleted").GetInt32());
        var info = await RequestAsync(HttpMethods.Get, $"{own}/information", grant: grant);
        Assert.AreEqual(StatusCodes.Status200OK, info.Status);
        using var information = JsonDocument.Parse(info.Body);
        Assert.IsTrue(JsonElement.DeepEquals(counts.RootElement, information.RootElement.GetProperty("history_counts")));

        var edit = fixture.Reader.EditedMessages(PrincipalFixture.Local(WorkspaceA), fixture.First.Scope, chat, "archive", null).Messages.Single();
        string historyPath = $"{own}/messages/{edit.Anchor.Message}/history";
        Assert.AreEqual(StatusCodes.Status400BadRequest,
            (await RequestAsync(HttpMethods.Get, $"{historyPath}?after=1&around={edit.Observation}", grant: grant)).Status);
        Assert.AreEqual(StatusCodes.Status404NotFound,
            (await RequestAsync(HttpMethods.Get, $"{own}/messages/{Message}/history?around={edit.Observation}", grant: grant)).Status);
        var history = await RequestAsync(HttpMethods.Get, $"{historyPath}?around={edit.Observation}", grant: grant);
        Assert.AreEqual(StatusCodes.Status200OK, history.Status);
        using var versions = JsonDocument.Parse(history.Body);
        Assert.IsFalse(versions.RootElement.GetProperty("has_earlier").GetBoolean());
        CollectionAssert.AreEqual(new[] { "Reply from A", "Reply from archive" }, versions.RootElement.GetProperty("revisions")
            .EnumerateArray().Select(row => row.GetProperty("text").GetString()).ToArray());

        var denied = await RequestAsync(HttpMethods.Post, Timeline(unshared.Scope.AccountId, unsharedChat), Anchor(unsharedChat), grant);
        Assert.AreEqual((StatusCodes.Status404NotFound, ""), denied);
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Post, Timeline(999, chat), Anchor(chat), grant));
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Get, $"{Timeline(unshared.Scope.AccountId, unsharedChat)}/history-counts", grant: grant));
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Get, $"{Timeline(unshared.Scope.AccountId, unsharedChat)}/media?topic=71", grant: grant));
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Get, $"{Timeline(unshared.Scope.AccountId, unsharedChat)}/pins?topic=71", grant: grant));

        string exportPath = $"{own}/exports";
        const string jsonExport = "{\"format\":\"json\",\"zone\":\"UTC\"}";
        Assert.AreEqual(StatusCodes.Status200OK, (await RequestAsync(HttpMethods.Get, exportPath, grant: grant)).Status);
        Assert.AreEqual(StatusCodes.Status400BadRequest, (await RequestAsync(HttpMethods.Post, exportPath, "{\"zone\":\"UTC\"}", grant)).Status);
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Post, $"{Timeline(unshared.Scope.AccountId, unsharedChat)}/exports", jsonExport, grant));
        var ready = await PrepareExport();
        Assert.AreEqual((StatusCodes.Status204NoContent, ""), await RequestAsync(HttpMethods.Head, ready, grant: grant));
        var download = await RequestAsync(HttpMethods.Get, ready, grant: grant);
        Assert.AreEqual(StatusCodes.Status200OK, download.Status);
        using var exportJson = JsonDocument.Parse(download.Body);
        Assert.AreEqual(1, exportJson.RootElement.GetProperty("schema_version").GetInt32());
        Assert.AreEqual(account, exportJson.RootElement.GetProperty("archive").GetProperty("account").GetInt64());
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Get, ready, grant: grant));
        var abandoned = await PrepareExport();
        Assert.AreEqual((StatusCodes.Status204NoContent, ""), await RequestAsync(HttpMethods.Delete, abandoned, grant: grant));
        Assert.AreEqual(denied, await RequestAsync(HttpMethods.Head, abandoned, grant: grant));
        var revokedExport = await PrepareExport();
        Assert.AreEqual((StatusCodes.Status204NoContent, ""), await RequestAsync(HttpMethods.Head, revokedExport, grant: grant));

        Assert.AreEqual((StatusCodes.Status204NoContent, ""), await RequestAsync(HttpMethods.Delete, "/api/v1/access", grant: grant));
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Get, revokedExport, grant: grant));
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Post, own, Anchor(chat), grant));
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Get, $"{own}/history-counts", grant: grant));
        Assert.AreEqual((StatusCodes.Status401Unauthorized, ""), await RequestAsync(HttpMethods.Get, copiedApi, grant: grant));
        var signedInAgain = await RequestAsync(HttpMethods.Post, signIn, credential);
        Assert.AreEqual(StatusCodes.Status200OK, signedInAgain.Status);
        using var reauthorized = JsonDocument.Parse(signedInAgain.Body);
        grant = reauthorized.RootElement.GetProperty("bearer").GetString()!;
        AssertTheme(await RequestAsync(HttpMethods.Get, themePath, grant: grant), "dark", themes.Length);
        await AssertLink(copied, account, chat, Message, null);

        static void AssertTheme((int Status, string Body) response, string mode, int revision)
        {
            Assert.AreEqual(StatusCodes.Status200OK, response.Status);
            using var json = JsonDocument.Parse(response.Body);
            Assert.AreEqual(mode, json.RootElement.GetProperty("theme").GetString());
            Assert.AreEqual(revision, json.RootElement.GetProperty("theme_revision").GetInt32());
        }

        async Task<string> PrepareExport()
        {
            var result = await RequestAsync(HttpMethods.Post, exportPath, jsonExport, grant);
            Assert.AreEqual(StatusCodes.Status201Created, result.Status);
            using var json = JsonDocument.Parse(result.Body);
            return $"{exportPath}/{json.RootElement.GetProperty("id").GetGuid():D}";
        }

        async Task<string> IssueLink(string conversation, long message)
        {
            var result = await RequestAsync(HttpMethods.Post, $"{conversation}/messages/{message}/link", grant: grant);
            Assert.AreEqual(StatusCodes.Status200OK, result.Status);
            using var json = JsonDocument.Parse(result.Body);
            string handle = json.RootElement.GetProperty("handle").GetString()!;
            Assert.IsTrue(Guid.TryParseExact(handle, "N", out var parsed) && parsed != Guid.Empty);
            return handle;
        }

        async Task AssertLink(string handle, long expectedAccount, long expectedChat, long message, int? topic)
        {
            var result = await RequestAsync(HttpMethods.Get, $"/api/v1/reader/message-links/{handle}", grant: grant);
            Assert.AreEqual(StatusCodes.Status200OK, result.Status);
            using var json = JsonDocument.Parse(result.Body);
            var target = json.RootElement;
            Assert.AreEqual(expectedAccount, target.GetProperty("account").GetInt64());
            Assert.AreEqual(expectedChat, target.GetProperty("chat").GetInt64());
            Assert.AreEqual(message, target.GetProperty("message").GetInt64());
            Assert.AreEqual(topic, target.GetProperty("topic").ValueKind == JsonValueKind.Null ? null : target.GetProperty("topic").GetInt32());
        }

        async Task AssertGallery(string query, string? category, params (long Message, int Topic)[] expected)
        {
            var response = await RequestAsync(HttpMethods.Get, galleryPath + query, grant: grant);
            Assert.AreEqual(StatusCodes.Status200OK, response.Status);
            using var gallery = JsonDocument.Parse(response.Body);
            var root = gallery.RootElement;
            Assert.AreEqual(category, root.GetProperty("category").GetString());
            var items = root.GetProperty("items").EnumerateArray().ToArray();
            CollectionAssert.AreEqual(expected, items.Select(item =>
                (item.GetProperty("anchor").GetProperty("message").GetInt64(), item.GetProperty("topic").GetInt32())).ToArray());
            if (expected.Any(item => item.Message == 19))
                Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), items[0].GetProperty("deleted_at").GetInt64());
        }

        async Task AssertPins(string query, int total, int active, (long Message, int? Topic)[] expected)
        {
            var response = await RequestAsync(HttpMethods.Get, pinPath + query, grant: grant);
            Assert.AreEqual(StatusCodes.Status200OK, response.Status);
            using var json = JsonDocument.Parse(response.Body);
            var result = json.RootElement;
            Assert.AreEqual(total, result.GetProperty("total").GetInt32());
            Assert.AreEqual(active, result.GetProperty("current").GetInt32());
            var items = result.GetProperty("pins").EnumerateArray().ToArray();
            CollectionAssert.AreEqual(expected, items.Select(item =>
            {
                var topic = item.GetProperty("topic");
                return (item.GetProperty("anchor").GetProperty("message").GetInt64(), topic.ValueKind == JsonValueKind.Null ? (int?)null : topic.GetInt32());
            }).ToArray());
            foreach (var item in items)
            {
                long message = item.GetProperty("anchor").GetProperty("message").GetInt64();
                Assert.AreEqual(message == 19, item.GetProperty("deleted").GetBoolean());
                Assert.AreEqual(message != 999, item.GetProperty("available").GetBoolean());
            }
        }

        async Task<(int Status, string Body)> RequestAsync(string method, string path, string? json = null, string? grant = null,
            bool? https = null, string? originHeader = null)
        {
            using var scope = app.Services.CreateScope();
            using var response = new MemoryStream();
            using var request = new MemoryStream(json is null ? [] : Encoding.UTF8.GetBytes(json));
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = path;
            context.Request.Method = method;
            int querySeparator = path.IndexOf('?');
            context.Request.Path = querySeparator < 0 ? path : path[..querySeparator];
            context.Request.QueryString = querySeparator < 0 ? QueryString.Empty : new(path[querySeparator..]);
            context.Request.Host = new(binding.Host);
            context.Request.Scheme = (https ?? stable) ? "https" : "http";
            context.Request.Headers.Origin = originHeader ?? binding.Origin;
            if (grant is not null)
                context.Request.Headers.Authorization = $"Bearer {grant}";
            if (json is not null)
            {
                context.Request.ContentType = "application/json";
                context.Request.ContentLength = request.Length;
                context.Request.Body = request;
            }
            context.Response.Body = response;
            await send(context);
            return (context.Response.StatusCode, Encoding.UTF8.GetString(response.ToArray()));
        }
    }

    [TestMethod]
    [DataRow("Reader.Snapshot")]
    [DataRow("Reader.Conversation")]
    [DataRow("Reader.Accounts")]
    [DataRow("Reader.Dashboard")]
    [DataRow("Reader.Roster")]
    [DataRow("Reader.Timeline")]
    [DataRow("Reader.Media")]
    [DataRow("Reader.History")]
    [DataRow("Reader.Retained")]
    [DataRow("Reader.Search")]
    [DataRow("Reader.ReadPreferences")]
    [DataRow("Reader.SavePreferences")]
    [DataRow("Reader.Storage")]
    [DataRow("Reader.ReadRuntime")]
    [DataRow("Reader.ReplayAfter")]
    [DataRow("Work.ReadJobs")]
    [DataRow("Work.Snapshot")]
    [DataRow("Work.Retry")]
    [DataRow("Work.RecheckStorage")]
    [DataRow("Original.Locate")]
    [DataRow("Original.Open")]
    [DataRow("Original.ReadBlock")]
    [DataRow("Telegram.Setup")]
    [DataRow("Telegram.Register")]
    [DataRow("Telegram.CreateAccount")]
    [DataRow("Telegram.Begin")]
    [DataRow("Telegram.Advance")]
    [DataRow("Telegram.Control")]
    [DataRow("Telegram.Discover")]
    [DataRow("Policy.ReadSelection")]
    [DataRow("Policy.SaveSelection")]
    public async Task ForeignAndMissingTargetsHaveTheSameOutcomeAndRevokedAccessIsRejected(string operation)
    {
        using var fixture = new ArchiveFixture();
        var access = new OwnerBrowserAccess(WorkspaceB, TimeProvider.System);
        string bearer = PrincipalFixture.Authorize(access);
        var principal = access.ResolvePrincipal(bearer);

        var foreign = await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => fixture.InvokeAsync(operation, principal, WorkspaceA));
        var missing = await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => fixture.InvokeAsync(operation, principal, MissingWorkspace));
        Assert.AreEqual(missing.Message, foreign.Message);

        access.Revoke(bearer);
        await Assert.ThrowsExactlyAsync<BrowserAccessExpiredException>(() => fixture.InvokeAsync(operation, principal, WorkspaceB));
    }

    [TestMethod]
    public void OverlappingIdentifiersResolveOnlyToThePrincipalsWorkspace()
    {
        using var fixture = new ArchiveFixture();
        var principal = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual(fixture.First.Scope.AccountId, fixture.Second.Scope.AccountId);
        Assert.AreEqual(fixture.FirstChat, fixture.SecondChat);
        Assert.AreEqual("Synthetic B", fixture.Reader.Accounts(principal, WorkspaceB).Single().Name);
        var query = new ReaderTimelineQuery(ReaderTimelinePage.Latest);
        var row = fixture.Reader.Timeline(principal, fixture.Second.Scope, fixture.SecondChat, query).Rows.Single();
        Assert.AreEqual(Message, row.Anchor.Message);
        Assert.AreEqual("pebble from B", row.Text);
        Assert.AreEqual(1L, fixture.Reader.Search(principal, fixture.Second.Scope, new ReaderSearchQuery("pebble")).MessageCount);
        Assert.AreEqual(1L, fixture.Reader.Search(principal, fixture.Second.Scope, new ReaderSearchQuery("peb")).MessageCount);
        Assert.AreEqual(0L, fixture.Reader.Search(principal, fixture.Second.Scope, new ReaderSearchQuery("from A")).MessageCount);

        var foreign = fixture.Reader.ReplayAfter(principal, WorkspaceB, fixture.FirstCursor);
        var missing = fixture.Reader.ReplayAfter(principal, WorkspaceB, fixture.FirstCursor with { Workspace = MissingWorkspace });
        Assert.AreEqual(missing, foreign);
    }

    [TestMethod]
    public void DashboardOnlyReportsGrantedAccountsAndDistinguishesPausedAndEmptyCapture()
    {
        using var fixture = new ArchiveFixture();
        fixture.PrepareDashboardAccounts();
        var dashboard = fixture.Reader.Dashboard(fixture.DashboardPrincipal, WorkspaceA);

        CollectionAssert.AreEqual(new[] { "Paused fixture", "Synthetic A" },
            dashboard.Accounts.Select(account => account.Name).ToArray());
        var paused = dashboard.Accounts[0];
        Assert.AreEqual(DashboardCaptureState.Paused, paused.Capture);
        Assert.IsNull(paused.LastCaptureAt);
        var receiving = dashboard.Accounts[1];
        Assert.AreEqual(DashboardCaptureState.Stale, receiving.Capture);
        Assert.IsNotNull(receiving.LastCaptureAt);
        Assert.AreEqual(1, receiving.SelectedChats);
        Assert.AreEqual(fixture.DashboardTime, dashboard.SampledAt);
    }

    [TestMethod]
    public void DashboardKeepsTheLatestCaptureCoverageWithItsArchiveAccount()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var other = PrincipalFixture.Local(WorkspaceB);
        DashboardAccount Local() => fixture.Reader.Dashboard(owner, WorkspaceA).Accounts.Single();

        Assert.IsNull(Local().LastCaptureCoverage);
        Assert.AreEqual(CaptureCommit.Committed, fixture.Metadata.CommitLive(new(fixture.First, 1, Guid.NewGuid(), null, [],
            CaptureCoverage.Unverified)));
        Assert.AreEqual(CaptureCommit.Committed, fixture.Metadata.CommitLive(new(fixture.Second, 1, Guid.NewGuid(), null, [],
            CaptureCoverage.Interrupted)));

        var unverified = Local();
        Assert.AreEqual(CaptureCoverage.Unverified, unverified.LastCaptureCoverage);
        Assert.AreEqual(ReaderProvenance.Live, unverified.LastCaptureKind);
        Assert.AreEqual(fixture.DashboardTime, unverified.LastCaptureAt);
        Assert.AreEqual(CaptureCoverage.Interrupted,
            fixture.Reader.Dashboard(other, WorkspaceB).Accounts.Single().LastCaptureCoverage);

        Assert.AreEqual(CaptureCommit.Committed, fixture.Metadata.CommitLive(new(fixture.First, 2, Guid.NewGuid(), null, [])));
        Assert.IsNull(Local().LastCaptureCoverage);
    }

    [TestMethod]
    public void DashboardRequiresRecentCaptureEvidenceFromTheCurrentAccountAndPolicy()
    {
        using var fixture = new ArchiveFixture();
        fixture.PrepareDashboardAccounts();
        var clock = new CaptureCheckClock(fixture.DashboardTime);
        var liveness = new CaptureLiveness(clock);
        var reader = fixture.ReaderWithClock(clock, liveness);
        DashboardAccount Sample() => reader.Dashboard(fixture.DashboardPrincipal, WorkspaceA).Accounts.Single(item => item.Id == fixture.First.Scope.AccountId);

        liveness.Record(fixture.Second);
        Assert.AreEqual(DashboardCaptureState.Stale, Sample().Capture);
        Assert.IsNull(Sample().LastCaptureCheckAt);

        liveness.Record(fixture.First);
        var fresh = Sample();
        Assert.AreEqual(DashboardCaptureState.Receiving, fresh.Capture);
        Assert.AreEqual(fixture.DashboardTime, fresh.LastCaptureCheckAt);
        clock.Elapsed = TimeSpan.FromSeconds(31);
        var stale = Sample();
        Assert.AreEqual(DashboardCaptureState.Stale, stale.Capture);
        Assert.IsTrue(stale.NeedsAttention);
        Assert.AreEqual(fresh.LastCaptureAt, stale.LastCaptureAt);
        Assert.AreEqual(fresh.LastCaptureCheckAt, stale.LastCaptureCheckAt);

        fixture.SetFixtureChatSelection(false);
        Assert.AreEqual(DashboardCaptureState.Off, Sample().Capture);
        var resumed = fixture.SetFixtureChatSelection(true);
        liveness.Record(fixture.First);
        Assert.AreEqual(DashboardCaptureState.Stale, Sample().Capture);
        Assert.IsNull(Sample().LastCaptureCheckAt);
        liveness.Record(resumed);
        Assert.AreEqual(DashboardCaptureState.Receiving, Sample().Capture);
        Assert.AreEqual(DashboardCaptureState.Paused, reader.Dashboard(fixture.DashboardPrincipal, WorkspaceA).Accounts[0].Capture);
    }

    private sealed class CaptureCheckClock(DateTimeOffset start) : TimeProvider
    {
        internal TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => start + Elapsed;
        public override long GetTimestamp() => Elapsed.Ticks;
    }

    [TestMethod]
    public void ViewerBootstrapAndReplayUseTheSameAccountGrantsAsTheDashboard()
    {
        using var fixture = new ArchiveFixture();
        var (reader, visible, selectedChat, from) = fixture.PrepareScopedReader();
        Assert.AreEqual(visible, fixture.Reader.Accounts(reader, WorkspaceA).Single().Id);
        Assert.AreEqual(visible, fixture.Reader.Dashboard(reader, WorkspaceA).Accounts.Single().Id);
        Assert.AreEqual(selectedChat, fixture.Reader.Snapshot(reader, WorkspaceA).Chats.Single().Chat);
        var chat = fixture.Reader.Conversation(reader, new(WorkspaceA, visible), selectedChat);
        Assert.AreEqual(selectedChat, chat.Chats.Single().Chat);
        Assert.ThrowsExactly<KeyNotFoundException>(() =>
            fixture.Reader.Conversation(reader, fixture.First.Scope, fixture.FirstChat));

        var replay = (ArchiveReplay.Available)fixture.Reader.ReplayAfter(reader, WorkspaceA, from);
        Assert.IsTrue(replay.Events.Length > 0);
        Assert.IsTrue(replay.Events.All(item => item.Account == visible));
        Assert.AreEqual(fixture.Reader.Snapshot(reader, WorkspaceA).Cursor, replay.Through);
        Assert.IsTrue(replay.Through.Sequence > replay.Events[^1].Cursor.Sequence);
        Assert.IsTrue(((ArchiveReplay.Available)fixture.Reader.ReplayAfter(reader, WorkspaceA, replay.Through)).Events.IsEmpty);
    }

    [TestMethod]
    public void SelectedChatReplayDisclosesOnlyCommitsThatAffectGrantedHistory()
    {
        using var fixture = new ArchiveFixture();
        long grantedChat = fixture.CaptureChangeFeed();
        var granted = new TelegramPeer(TelegramPeerKind.Channel, 411);
        var hidden = new TelegramPeer(TelegramPeerKind.Group, 99);
        var archive = fixture.Metadata;
        var scope = fixture.First.Scope;
        var reader = fixture.CreateSelectedChatReader(grantedChat);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var authority = archive.ReadTelegramLivePlan(scope)!.Authority;
        var from = fixture.Reader.Snapshot(reader, WorkspaceA).Cursor;

        var hiddenChange = new MessageObservation(hidden, 19, new(0, 32), [53], new PresentMessage("Synthetic private message", []));
        fixture.CommitFixtures([hiddenChange], authority, previousReceipt: 5);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new(hidden, "Synthetic private rename")]));
        var onlyHidden = (ArchiveReplay.Available)fixture.Reader.ReplayAfter(reader, WorkspaceA, from);
        Assert.IsTrue(onlyHidden.Events.IsEmpty);
        Assert.IsGreaterThan(from.Sequence, onlyHidden.Through.Sequence);
        var ownerEvents = (ArchiveReplay.Available)fixture.Reader.ReplayAfter(owner, WorkspaceA, from);
        CollectionAssert.AreEqual(new[] { ArchiveResource.Archive, ArchiveResource.Account }, ownerEvents.Events.Select(item => item.Resource).ToArray());

        var poll = new ArchivedMessageDetail.Poll("Synthetic question", false, false, [new("a", "One")],
            new(1, [new("a", 1, null)]));
        var visible = new MessageObservation(granted, 19, new(411, 5), [54],
            new PresentMessage("Synthetic permitted message", [], Detail: poll, PollId: 900));
        var anotherHiddenChange = hiddenChange with { MessageId = 20, Transition = new(0, 33), SourceIdentity = [55] };
        fixture.CommitFixtures([visible, anotherHiddenChange], authority, previousReceipt: 6);
        var pollResult = new PollObservation(900, null, null, poll with { Results = new(2, [new("a", 2, null)]) });
        fixture.CommitFixtures([pollResult], authority, previousReceipt: 7);
        var after = (ArchiveReplay.Available)fixture.Reader.ReplayAfter(reader, WorkspaceA, onlyHidden.Through);
        Assert.HasCount(2, after.Events);
        Assert.IsTrue(after.Events.All(item => item.Account == scope.AccountId && item.Resource == ArchiveResource.Archive));
        Assert.AreEqual(after.Through, after.Events[^1].Cursor);
        Assert.AreEqual(2, ((ArchivedMessageDetail.Poll)fixture.Reader.Timeline(reader, scope, grantedChat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor.Message == 19).Detail!).Results?.Total);
        Assert.IsTrue(((ArchiveReplay.Available)fixture.Reader.ReplayAfter(reader, WorkspaceA, after.Through)).Events.IsEmpty);

        fixture.ExpireReplay(WorkspaceA);
        Assert.AreEqual(new ArchiveReplay.Rejected(ReplayRejection.Expired), fixture.Reader.ReplayAfter(reader, WorkspaceA, from));
        Assert.AreEqual("Synthetic permitted message", fixture.Reader.Timeline(reader, scope, grantedChat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor.Message == 19).Text);
        fixture.RevokeSelectedChatReader();
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.ReplayAfter(reader, WorkspaceA, after.Through));
    }

    [TestMethod]
    public void ViewerPreferencesFollowTheSignedInReaderAndHideARevokedLocation()
    {
        using var fixture = new ArchiveFixture();
        var (reader, visible, chat, _) = fixture.PrepareScopedReader();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var operations = fixture.Reader;
        var privateLocation = new ReaderPreferenceChange.Location(fixture.First.Scope.AccountId, fixture.FirstChat);
        operations.SavePreferences(owner, WorkspaceA, privateLocation);
        operations.SavePreferences(owner, WorkspaceA, new ReaderPreferenceChange.SetTheme(ReaderTheme.Dark, 0));

        Assert.AreEqual(new ReaderPreferences(null, null, false, ReaderTheme.System, 0), operations.ReadPreferences(reader, WorkspaceA));
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.SavePreferences(reader, WorkspaceA, privateLocation));
        operations.SavePreferences(reader, WorkspaceA, new ReaderPreferenceChange.Location(visible, chat));
        Assert.AreEqual(new ReaderPreferences(visible, chat, false, ReaderTheme.Light, 1),
            operations.SavePreferences(reader, WorkspaceA, new ReaderPreferenceChange.SetTheme(ReaderTheme.Light, 0)));
        Assert.AreEqual(new ReaderPreferences(privateLocation.Account, privateLocation.Chat, false, ReaderTheme.Dark, 1),
            operations.ReadPreferences(owner, WorkspaceA));

        fixture.RemoveSyntheticGrant(new(WorkspaceA, visible), reader.ApplicationUser);
        Assert.AreEqual(new ReaderPreferences(null, null, true, ReaderTheme.Light, 1), operations.ReadPreferences(reader, WorkspaceA));
        Assert.AreEqual(new ReaderPreferences(null, null, true, ReaderTheme.System, 2),
            operations.SavePreferences(reader, WorkspaceA, new ReaderPreferenceChange.SetTheme(ReaderTheme.System, 1)));
    }

    [TestMethod]
    public void SelectedChatGrantLimitsNavigationAndDoesNotFollowAMigrationIntoAnUngrantedChat()
    {
        using var fixture = new ArchiveFixture();
        long granted = fixture.CaptureCardChangesAndMigration();
        fixture.CaptureMigrationExportReplies();
        var scope = fixture.First.Scope;
        var operations = fixture.Reader;
        var reader = fixture.CreateSelectedChatReader(granted);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var hiddenAnchor = new ReaderAnchor(fixture.FirstChat, Message);
        Guid hiddenLink = operations.CreateArchivedMessageLink(owner, scope, hiddenAnchor);
        Guid grantedLink = operations.CreateArchivedMessageLink(reader, scope, new(granted, Message));

        Assert.AreEqual(scope.AccountId, operations.Accounts(reader, WorkspaceA).Single().Id);
        Assert.AreEqual(granted, operations.Roster(reader, scope, null).Chats.Single().Chat);
        Assert.AreEqual(granted, operations.Snapshot(reader, WorkspaceA).Chats.Single().Chat);
        var conversation = operations.Conversation(reader, scope, granted);
        Assert.IsNull(conversation.Migration);
        Assert.IsTrue(conversation.Messages.Any(row => row.Text == "Successor proof"));
        Assert.IsFalse(conversation.Messages.Any(row => row.Text == "pebble from A"));
        Assert.AreEqual(granted, operations.ResolveArchivedMessageLink(reader, grantedLink).Chat);
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.ResolveArchivedMessageLink(reader, hiddenLink));
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.ResolveArchivedMessageLink(reader, Guid.NewGuid()));
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.Conversation(reader, scope, fixture.FirstChat));

        var query = new ReaderTimelineQuery(ReaderTimelinePage.Latest);
        var timeline = operations.Timeline(reader, scope, granted, query);
        Assert.IsNull(timeline.Migration);
        Assert.IsTrue(timeline.Rows.All(row => row.Anchor.Chat == granted));
        Assert.IsNull(timeline.Rows.Single(row => row.Anchor.Message == 18).Reply?.Anchor);
        Assert.IsNull(operations.MessageInformation(reader, scope, new(granted, 18)).Reply?.Anchor);
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.Timeline(reader, scope, fixture.FirstChat, query));
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.SavePreferences(reader, WorkspaceA,
            new ReaderPreferenceChange.Location(scope.AccountId, fixture.FirstChat)));
        Assert.AreEqual(granted, operations.SavePreferences(reader, WorkspaceA, new ReaderPreferenceChange.Location(scope.AccountId, granted)).Chat);

        using var delivery = reader.OpenStream();
        fixture.RevokeSelectedChatReader();
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => operations.ResolveArchivedMessageLink(reader, grantedLink));
        Assert.IsTrue(delivery.Revoked.IsCancellationRequested);
        Assert.IsNotNull(operations.Timeline(owner, scope, granted, query).Migration);
    }

    [TestMethod]
    public void AccountQueriesCountOnlyTheGrantedChatAndNeverReuseTheOwnersStatistics()
    {
        using var fixture = new ArchiveFixture();
        long granted = fixture.CaptureChangeFeed();
        var scope = fixture.First.Scope;
        var operations = fixture.Reader;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var reader = fixture.CreateSelectedChatReader(granted);

        var ownerStatistics = operations.Statistics(owner, scope, null, true);
        var scoped = operations.Statistics(reader, scope, null, false);
        Assert.AreEqual(2, ownerStatistics.Counts.Chats);
        Assert.AreEqual(1, scoped.Counts.Chats);
        Assert.AreEqual(1, scoped.Counts.Messages);
        Assert.IsFalse(scoped.CanViewStorage);
        Assert.AreEqual(ownerStatistics, operations.Statistics(owner, scope, null, false));
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.Statistics(reader, scope, fixture.FirstChat, false));

        var results = operations.Search(reader, scope, new("edit"));
        Assert.AreEqual(1, results.MessageCount);
        Assert.AreEqual(granted, results.Messages.Single().Anchor.Chat);
        Assert.AreEqual(0, operations.Search(reader, scope, new("acoustic")).TranscriptCount);
        Assert.IsGreaterThan(0, operations.Search(owner, scope, new("acoustic")).TranscriptCount);
        Assert.AreEqual(granted, operations.Search(reader, scope, new("synthetic")).Chats.Single().Id);
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.Search(reader, scope, new("edit", fixture.FirstChat)));

        var filters = new ReaderChangeFilters(ReaderChangeKind.All, ReaderChangePeriod.All);
        operations.SaveChangeFilters(reader, scope, filters);
        var feed = operations.Changes(reader, scope, new());
        var change = feed.Items.Single();
        Assert.AreEqual(granted, change.Anchor.Chat);
        Assert.AreEqual("Old second chat edit", change.Preview);
        Assert.AreEqual(1, feed.Unseen);
        Assert.AreEqual(change.Cursor.Commit, feed.ThroughCommit);
        Assert.ThrowsExactly<KeyNotFoundException>(() => operations.Changes(reader, scope, new(fixture.FirstChat)));
        Assert.ThrowsExactly<ArgumentException>(() => operations.MarkChangesSeen(reader, scope, feed.ThroughCommit + 1));
        operations.MarkChangesSeen(reader, scope, feed.ThroughCommit);
        fixture.CaptureAdditionalChange();
        var afterHiddenChange = operations.Changes(reader, scope, new());
        Assert.AreEqual(feed.ThroughCommit, afterHiddenChange.ThroughCommit);
        Assert.AreEqual(0, afterHiddenChange.Unseen);
        Assert.AreEqual(filters, afterHiddenChange.Filters);
    }

    [TestMethod]
    public async Task TheLocalOwnerCanProvisionAndRevokeANamedReaderWithoutChangingArchiveHistory()
    {
        using var fixture = new ArchiveFixture();
        var (other, _) = fixture.Seed(WorkspaceA, 103, "Other shared account");
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        byte[] thumbnail = AttachmentThumbnailTests.SampleJpeg();
        var (allowedMedia, hiddenMedia, withoutThumbnail) = fixture.CaptureReaderThumbnails(thumbnail);
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var access = new OwnerBrowserAccess(WorkspaceA, clock, fixture.Metadata.ReadWorkspaceAccess);
        var administrator = fixture.ConfigureAdministrator(access);
        string owner = administrator.SignIn(ArchiveFixture.ExportPassword);
        var readers = new LocalReaders(fixture.Metadata, access, clock);
        using var binding = new OwnerLoopback(McpFixtureOrigin.Host, 0);
        var wire = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = wire.PropertyNamingPolicy;
            options.SerializerOptions.RespectNullableAnnotations = true;
        });
        await using var app = builder.Build();
        app.UseRouting();
        app.MapBrowserAccess(access, administrator, binding, fixture.Root);
        app.MapLocalReaders(access, readers);
        app.MapArchiveReader(access, fixture.Reader);
        using var exports = new PreparedChatExports(fixture.ExportWriter(), fixture.Root);
        app.MapArchiveChatExports(access, exports);
        app.UseEndpoints(_ => { });
        var send = ((IApplicationBuilder)app).Build();

        const string collection = "/api/v1/access/readers";
        const string signIn = "/api/v1/access/reader-login";
        string timeline = $"/api/v1/reader/accounts/{scope.AccountId}/chats/{chat}";
        string ThumbnailPath(long media, long? account = null) =>
            $"/api/v1/reader/accounts/{account ?? scope.AccountId}/media/{media}/thumbnail";
        const string password = "Synthetic named reader password";
        const string replacement = "Synthetic replacement credential";
        var grants = new[] { new LocalReaderGrant(scope.AccountId, chat), new LocalReaderGrant(other.Scope.AccountId, null) };
        var create = new { name = "Proof-Reader", password, grants };
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Get, collection, null)).Status);
        var created = await Request(HttpMethods.Post, collection, owner, create);
        Assert.AreEqual(StatusCodes.Status201Created, created.Status);
        using var createdBody = JsonDocument.Parse(created.Body);
        long id = createdBody.RootElement.GetProperty("id").GetInt64();
        string detail = $"{collection}/{id}";
        Assert.AreEqual(detail, created.Location);
        Assert.AreEqual("proof-reader", createdBody.RootElement.GetProperty("name").GetString());
        Assert.IsFalse(created.Body.Contains(password, StringComparison.Ordinal));
        Assert.AreEqual(StatusCodes.Status409Conflict, (await Request(HttpMethods.Post, collection, owner, create)).Status);
        Assert.AreEqual(StatusCodes.Status404NotFound, (await Request(HttpMethods.Post, collection, owner,
            new { name = "invalid-target", password, grants = new[] { new LocalReaderGrant(scope.AccountId, long.MaxValue) } })).Status);
        Assert.AreEqual(StatusCodes.Status200OK, (await Request(HttpMethods.Get, detail, owner)).Status);

        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Post, signIn, null,
            new { name = "proof-reader", password = replacement })).Status);
        string bearer = await ReaderSignIn("PROOF-READER", password);
        var principal = access.ResolvePrincipal(bearer);
        Assert.AreEqual(id, principal.ApplicationUser);
        Assert.HasCount(2, fixture.Reader.Accounts(principal, WorkspaceA));
        Assert.AreEqual(StatusCodes.Status200OK, (await Request(HttpMethods.Get, "/api/v1/reader/accounts", bearer)).Status);
        Assert.AreEqual(StatusCodes.Status200OK, (await Request(HttpMethods.Get, $"{timeline}/history-counts", bearer)).Status);
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Get, ThumbnailPath(allowedMedia), null)).Status);
        var jpeg = await Request(HttpMethods.Get, ThumbnailPath(allowedMedia), bearer);
        Assert.AreEqual(StatusCodes.Status200OK, jpeg.Status);
        Assert.AreEqual("image/jpeg", jpeg.ContentType);
        Assert.AreEqual("no-store", jpeg.CacheControl);
        CollectionAssert.AreEqual(thumbnail, jpeg.Bytes);
        foreach (var path in new[] { ThumbnailPath(hiddenMedia), ThumbnailPath(withoutThumbnail),
                     ThumbnailPath(long.MaxValue), ThumbnailPath(allowedMedia, other.Scope.AccountId) })
        {
            var denied = await Request(HttpMethods.Get, path, bearer);
            Assert.AreEqual(StatusCodes.Status404NotFound, denied.Status);
            Assert.HasCount(0, denied.Bytes);
        }
        var attached = fixture.Reader.Timeline(principal, scope, chat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor.Message == 18).Media;
        Assert.IsTrue(attached.Single(item => item.Id == allowedMedia).HasThumbnail);
        Assert.IsFalse(attached.Single(item => item.Id == withoutThumbnail).HasThumbnail);
        Assert.AreEqual(StatusCodes.Status404NotFound, (await Request(HttpMethods.Get, $"{timeline}/exports", bearer)).Status);
        Assert.AreEqual(StatusCodes.Status404NotFound, (await Request(HttpMethods.Get, collection, bearer)).Status);
        using var delivery = principal.OpenStream();
        var selectedOnly = new[] { grants[0] };
        var update = new { revision = 0, active = true, password = replacement, grants = selectedOnly };
        Assert.AreEqual(StatusCodes.Status404NotFound, (await Request(HttpMethods.Put, detail, bearer, update)).Status);
        Assert.AreEqual(StatusCodes.Status200OK, (await Request(HttpMethods.Put, detail, owner, update)).Status);
        Assert.IsTrue(delivery.Revoked.IsCancellationRequested);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => principal.Admit(() => true));
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Get, $"{timeline}/history-counts", bearer)).Status);
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Get, ThumbnailPath(allowedMedia), bearer)).Status);
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Post, signIn, null,
            new { name = "proof-reader", password })).Status);
        Assert.AreEqual(StatusCodes.Status409Conflict, (await Request(HttpMethods.Put, detail, owner, update)).Status);

        var restricted = access.ResolvePrincipal(await ReaderSignIn("proof-reader", replacement));
        Assert.AreEqual(scope.AccountId, fixture.Reader.Accounts(restricted, WorkspaceA).Single().Id);
        Assert.IsTrue(fixture.Reader.Timeline(restricted, scope, chat, new(ReaderTimelinePage.Latest)).Rows
            .Any(row => row.Anchor.Message == Message));
        Assert.AreEqual(StatusCodes.Status200OK, (await Request(HttpMethods.Put, detail, owner,
            new { revision = 1, active = false, grants = selectedOnly })).Status);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => restricted.Admit(() => true));
        Assert.AreEqual(StatusCodes.Status401Unauthorized, (await Request(HttpMethods.Post, signIn, null,
            new { name = "proof-reader", password = replacement })).Status);
        Assert.HasCount(2, fixture.Reader.Accounts(access.ResolvePrincipal(owner), WorkspaceA));
        Assert.AreEqual("pebble from A",
            fixture.Reader.Timeline(access.ResolvePrincipal(owner), scope, chat, new(ReaderTimelinePage.Latest)).Rows
                .Single(row => row.Anchor.Message == Message).Text);

        async Task<string> ReaderSignIn(string name, string secret)
        {
            var signedIn = await Request(HttpMethods.Post, signIn, null, new { name, password = secret });
            Assert.AreEqual(StatusCodes.Status200OK, signedIn.Status);
            using var response = JsonDocument.Parse(signedIn.Body);
            Assert.AreEqual("proof-reader", response.RootElement.GetProperty("name").GetString());
            return response.RootElement.GetProperty("bearer").GetString()!;
        }

        async Task<(int Status, string Body, string? Location, byte[] Bytes, string? ContentType, string CacheControl)> Request(
            string method, string path, string? grant, object? input = null)
        {
            using var services = app.Services.CreateScope();
            using var response = new MemoryStream();
            using var request = new MemoryStream(input is null ? [] : JsonSerializer.SerializeToUtf8Bytes(input, wire));
            var context = new DefaultHttpContext { RequestServices = services.ServiceProvider };
            context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = path;
            context.Request.Method = method;
            context.Request.Path = path;
            context.Request.Host = new(binding.Host);
            context.Request.Headers.Origin = binding.Origin;
            if (grant is not null)
                context.Request.Headers.Authorization = $"Bearer {grant}";
            if (input is not null)
            {
                context.Request.ContentType = "application/json";
                context.Request.ContentLength = request.Length;
                context.Request.Body = request;
            }
            context.Response.Body = response;
            await send(context);
            byte[] bytes = response.ToArray();
            return (context.Response.StatusCode, Encoding.UTF8.GetString(bytes), context.Response.Headers.Location.FirstOrDefault(),
                bytes, context.Response.ContentType, context.Response.Headers.CacheControl.ToString());
        }
    }

    [TestMethod]
    public void CurrentWorkKeepsActionableJobsAndCompletedMediaStaysInAuthorizedHistory()
    {
        using var fixture = new ArchiveFixture();
        var retained = fixture.CaptureOfflineExportFixture(checkPublicationAfterCleanup: true);
        var (reader, visible, _, _) = fixture.PrepareScopedReader();
        var owner = PrincipalFixture.Local(WorkspaceA);
        long account = fixture.First.Scope.AccountId;

        var history = fixture.ReadWork(owner, account, true);
        var completed = history.Jobs.Single(job => job.Original?.Id == retained.Recording.Value);
        Assert.AreEqual(ArchiveJobStatus.Complete, completed.Status);
        Assert.AreEqual((long)retained.Bytes.Length, completed.Progress);
        Assert.AreEqual((long?)retained.Bytes.Length, completed.Total);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), completed.LastSuccessAt);

        fixture.MaintainRetention();
        history = fixture.ReadWork(owner, account, true);
        Assert.AreEqual(completed, history.Jobs.Single(job => job.Original?.Id == retained.Recording.Value));

        var current = fixture.ReadWork(owner, account, false);
        Assert.AreEqual(history.Cursor, current.Cursor);
        Assert.IsTrue(current.Jobs.Any(job => job.Kind == ArchiveJobKind.Backfill && job.Total is null));
        CollectionAssert.AreEqual(history.Jobs.Where(job => job.Status is not (ArchiveJobStatus.Complete or ArchiveJobStatus.Cancelled))
            .Select(job => job.Id).ToArray(), current.Jobs.Select(job => job.Id).ToArray());

        var downloaded = fixture.Work.ReadJobs(owner, WorkspaceA, account, 0, downloadedOnly: true);
        Assert.IsNotEmpty(downloaded);
        Assert.IsTrue(downloaded.Any(job => job.Original?.Id == retained.Recording.Value));
        Assert.IsTrue(downloaded.All(job => job.Original is not null && job.Status == ArchiveJobStatus.Complete));
        CollectionAssert.AreEqual(downloaded.Select(job => job.Id).OrderDescending().ToArray(),
            downloaded.Select(job => job.Id).ToArray());
        CollectionAssert.AreEqual(downloaded.Skip(1).ToArray(),
            fixture.Work.ReadJobs(owner, WorkspaceA, account, downloaded[0].Id, downloadedOnly: true).ToArray());

        var granted = fixture.ReadWork(reader, null, false);
        Assert.IsNotEmpty(granted.Jobs);
        Assert.IsTrue(granted.Jobs.All(job => job.Account == visible));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.ReadWork(reader, account, true));
        Assert.IsFalse(fixture.Work.ReadJobs(reader, WorkspaceA, null, 0, downloadedOnly: true).Any(job => job.Account == account));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Work.ReadJobs(reader, WorkspaceA, account, 0, downloadedOnly: true));
    }

    [TestMethod]
    public void ABackfillRetryPreservesTheLastSuccessfulStepInTheWorkSnapshot()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        long account = fixture.First.Scope.AccountId;
        var archive = fixture.Metadata;
        var claim = archive.TryClaimTelegramHistory(fixture.First);
        Assert.IsNotNull(claim);
        var before = fixture.ReadWork(owner, account, false).Jobs.Single(job => job.Id == claim.Job);
        Assert.AreEqual(ArchiveJobStatus.Running, before.Status);
        Assert.IsNull(before.LastSuccessAt);
        var earlier = new MessageObservation(claim.Request.Peer, 16, null, [1], new PresentMessage("Earlier synthetic message", []));
        Assert.IsTrue(archive.TryCommitTelegramHistory(claim, new(claim.Request, 16, 16, [earlier])));
        var succeeded = fixture.ReadWork(owner, account, false).Jobs.Single(job => job.Id == claim.Job);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), succeeded.LastSuccessAt);
        Assert.AreEqual(1, succeeded.Progress);

        fixture.AdvanceCaptureClock(TimeSpan.FromMinutes(1));
        var retry = archive.TryClaimTelegramHistory(fixture.First);
        Assert.IsNotNull(retry);
        Assert.AreEqual(claim.Job, retry.Job);
        archive.RetryTelegramHistory(retry, fixture.DashboardTime.AddMinutes(2));
        var backedOff = fixture.ReadWork(owner, account, false).Jobs.Single(job => job.Id == claim.Job);
        Assert.AreEqual(ArchiveJobStatus.RetryScheduled, backedOff.Status);
        Assert.AreEqual(1, backedOff.Failures);
        Assert.AreEqual(succeeded.LastSuccessAt, backedOff.LastSuccessAt);
    }

    [TestMethod]
    public void ChatRosterPagesWithoutDuplicatesAndSkipsDeletedMessagesInThePreview()
    {
        using var fixture = new ArchiveFixture();
        fixture.PreparePagedRoster();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var first = fixture.Reader.Roster(principal, fixture.First.Scope, null);
        Assert.AreEqual(50, first.Chats.Count);
        Assert.IsNotNull(first.Next);
        var second = fixture.Reader.Roster(principal, fixture.First.Scope, first.Next);
        Assert.AreEqual(2, second.Chats.Count);
        Assert.IsNull(second.Next);
        var chats = first.Chats.Concat(second.Chats).ToArray();
        Assert.AreEqual(52, chats.Select(chat => chat.Chat).Distinct().Count());
        Assert.IsTrue(chats.All(chat => chat.AccountName == "Synthetic A"));
        var preview = chats.Single(chat => chat.Chat == fixture.FirstChat);
        Assert.AreEqual("You: newest retained preview", preview.Preview);
        Assert.AreEqual(1_700_000_000, preview.SourceTime);
        Assert.AreEqual("12 members", chats.Single(chat => chat.Name == "Extra 1").Preview);
        Assert.AreEqual("@synthetic_proofs", chats.Single(chat => chat.Name == "Extra 2").Preview);
        Assert.AreEqual("Group", chats.Single(chat => chat.Name == "Extra 3").Preview);
        Assert.AreEqual("Voice message", chats.Single(chat => chat.Name == "Extra 4").Preview);
    }

    [TestMethod]
    public async Task NativeExportUsesTheSameFormatsAndRequiresAdministratorAccess()
    {
        using var fixture = new ArchiveFixture();
        var media = fixture.CaptureOfflineExportFixture();
        fixture.ConfigureExportAdministrator();
        var files = new FixtureArchiveFiles();
        string jsonPath = Path.Combine(fixture.Root, "native.json");
        string zipPath = Path.Combine(fixture.Root, "native.zip");
        string[] command =
        [
            "export-chat", "--data-dir", fixture.Root, "--account", fixture.First.Scope.AccountId.ToString(),
            "--chat", fixture.FirstChat.ToString(), "--format", "json", "--out", jsonPath,
        ];
        var json = NativeChatExport.Parse(command);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => fixture.RunNativeExport(json, media.Store, files,
            () => "Synthetic wrong password", CancellationToken.None));
        Assert.IsFalse(File.Exists(jsonPath));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => fixture.RunNativeExport(json with { Account = 9999 }, media.Store,
            files, () => ArchiveFixture.ExportPassword, CancellationToken.None));
        Assert.IsFalse(File.Exists(jsonPath));
        Assert.AreEqual(jsonPath, await fixture.RunNativeExport(json, media.Store, files, () => ArchiveFixture.ExportPassword, CancellationToken.None));
        using (var archive = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath)))
            Assert.AreEqual(1, archive.RootElement.GetProperty("schema_version").GetInt32());
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.RunNativeExport(json, media.Store, files,
            () => ArchiveFixture.ExportPassword, CancellationToken.None));

        var zip = NativeChatExport.Parse([.. command[..^3], "html-zip", "--out", zipPath, "--media", "files",
            "--max-file-mib", "1", "--link-playback", "--zone", "UTC"]);
        Assert.AreEqual(1024L * 1024, zip.Selection.MaxFileBytes);
        Assert.IsFalse(zip.Selection.EmbedPlayback);
        Assert.AreEqual(zipPath, await fixture.RunNativeExport(zip, media.Store, files, () => ArchiveFixture.ExportPassword, CancellationToken.None));
        using (var saved = ZipFile.OpenRead(zipPath))
        {
            Assert.IsNull(saved.GetEntry($"media/{media.Recording.Value}.png"));
            StringAssert.Contains(ReadZipText(saved, "page-0001.html"), "Media category excluded");
        }
        Assert.ThrowsExactly<ArgumentException>(() => NativeChatExport.Parse([.. command, "--through", "2023-02-29"]));
        Assert.ThrowsExactly<ArgumentException>(() => NativeChatExport.Parse([.. command, "--link-playback"]));
        Assert.ThrowsExactly<ArgumentException>(() => NativeChatExport.Parse([.. command[..^1], zipPath]));
        Assert.ThrowsExactly<ArgumentException>(() =>
            NativeChatExport.Parse([.. command[..^1], Path.Combine(fixture.Root, "protected.txt:stream.json")]));
        using var cancellation = new CancellationTokenSource();
        files.OpeningOutput = _ => cancellation.Cancel();
        string canceledPath = Path.Combine(fixture.Root, "canceled.json");
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => fixture.RunNativeExport(json with { Output = canceledPath },
            media.Store, files, () => ArchiveFixture.ExportPassword, cancellation.Token));
        Assert.IsFalse(File.Exists(canceledPath));
        Assert.IsEmpty(Directory.GetFiles(fixture.Root, ".televault-export-*.partial"));
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(fixture.Root, "viewer-exports"), "*.partial"));
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(fixture.Root, "secrets"), "native-export-*.pending"));

        string? conflictingFile = null;
        files.OpeningOutput = path =>
        {
            conflictingFile = path;
            File.WriteAllText(path, "Existing synthetic file");
        };
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.RunNativeExport(json with { Output = canceledPath },
            media.Store, files, () => ArchiveFixture.ExportPassword, CancellationToken.None));
        Assert.IsFalse(File.Exists(canceledPath));
        Assert.AreEqual("Existing synthetic file", File.ReadAllText(conflictingFile!));
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(fixture.Root, "secrets"), "native-export-*.pending"));
    }

    [TestMethod]
    public void NativeExportRestartDiscardsOnlyTrackedTemporaryCopiesAndRetriesDetachedDestinations()
    {
        using var fixture = new ArchiveFixture();
        var files = new FixtureArchiveFiles();
        var protector = new FixtureViewerProtector();
        string secrets = Path.Combine(fixture.Root, "secrets");
        string destination = Directory.CreateDirectory(Path.Combine(fixture.Root, "exports")).FullName;
        var recovery = new NativeExportRecovery(secrets, fixture.Metadata.Identity, protector, files);
        var interrupted = recovery.Track(destination);
        File.WriteAllText(interrupted.Temporary, "Interrupted synthetic export");

        string unrelated = Path.Combine(destination, $".televault-export-{Guid.NewGuid():N}.partial");
        File.WriteAllText(unrelated, "Unrelated synthetic file");
        string completed = Path.Combine(destination, "complete.json");
        File.WriteAllText(completed, "Completed synthetic export");
        var afterPublish = recovery.Track(destination);

        new NativeExportRecovery(secrets, new ArchiveIdentity("0123456789abcdef0123456789abcdee"), protector, files).Recover();
        Assert.IsTrue(File.Exists(interrupted.Temporary));
        Assert.IsTrue(File.Exists(interrupted.Marker));

        string detached = destination + "-detached";
        Directory.Move(destination, detached);
        new NativeExportRecovery(secrets, fixture.Metadata.Identity, protector, files).Recover();
        Assert.IsTrue(File.Exists(interrupted.Marker));
        Directory.Move(detached, destination);

        new NativeExportRecovery(secrets, fixture.Metadata.Identity, protector, files).Recover();
        Assert.IsFalse(File.Exists(interrupted.Temporary));
        Assert.IsFalse(File.Exists(interrupted.Marker));
        Assert.IsFalse(File.Exists(afterPublish.Marker));
        Assert.AreEqual("Unrelated synthetic file", File.ReadAllText(unrelated));
        Assert.AreEqual("Completed synthetic export", File.ReadAllText(completed));
    }

    private sealed class FixtureArchiveFiles : IArchiveFiles
    {
        internal Action<string>? OpeningOutput { get; set; }
        internal Action<string>? OpeningFile { get; set; }
        internal IOException? PinFailure { get; set; }

        public string LocalPath(string path) => Path.GetFullPath(path);
        public IDisposable PinFolder(string path, bool create)
        {
            if (create)
                Directory.CreateDirectory(path);
            return Directory.Exists(path) ? new FixturePin() : throw new DirectoryNotFoundException();
        }
        public IPinnedDirectory PinDirectory(string path)
        {
            if (PinFailure is { } error)
                throw error;
            return Directory.Exists(path) ? new FixturePin() : throw new DirectoryNotFoundException();
        }

        public FileStream OpenFile(string path, FileAccess access, FileShare share, FileMode mode)
        {
            OpeningFile?.Invoke(path);
            if (Path.GetFileName(path).StartsWith(".televault-export-", StringComparison.Ordinal))
                OpeningOutput?.Invoke(path);
            return new FileStream(path, mode, access, share);
        }

        public bool TryPublish(string source, string destination, bool replace = false)
        {
            File.Move(source, destination, replace);
            return true;
        }

        public void Lock(FileStream file) => throw new NotSupportedException();

        private sealed class FixturePin : IPinnedDirectory
        {
            public uint Volume => 1;
            public void Dispose() { }
        }
    }

    [TestMethod]
    public void ConfirmedArchiveErasureIsScopedAndRetriesFileCleanup()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var first = fixture.First.Scope;
        var (secondAuthority, secondChat) = fixture.Seed(WorkspaceA, 103, "Other archive");
        var second = secondAuthority.Scope;
        var sample = fixture.CaptureOfflineExportFixture();
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var located = new OriginalOperations(archive, sample.Store).Locate(owner, first, sample.Recording, anchor);
        Assert.IsNotNull(located);
        var original = located.Original;
        var platform = new FixtureArchiveFiles();
        string databaseDirectory = Path.Combine(fixture.Root, "database");
        Directory.CreateDirectory(databaseDirectory);
        File.Copy(Path.Combine(fixture.Root, "store.id"), Path.Combine(databaseDirectory, "store.id"));
        var media = LocalMediaStore.Open(fixture.Root, archive.Identity, create: true, platform);
        var chunk = MediaChunk.FromBytes(0, sample.Bytes);
        media.Stage(original.Key, chunk, sample.Bytes);
        media.Publish(new(original.Key, sample.Bytes.Length, [chunk]));
        // A partially resumed download can also leave a staged copy of a recorded object.
        media.Stage(original.Key, chunk, sample.Bytes);
        var unrelated = MediaObjectKey.Create();
        media.Stage(unrelated, chunk, sample.Bytes);
        media.Publish(new(unrelated, sample.Bytes.Length, [chunk]));

        using var exports = new PreparedChatExports(fixture.ExportWriter(), fixture.Root, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        var erasure = new ArchiveErasure(archive, media, exports);
        var account = archive.ReadTelegramAccount(first)!;
        ArchiveErasureResult Delete(TelegramAccountSnapshot state, string label, Principal caller) =>
            erasure.Delete(caller, first, state.Authorization.Revision, label, CancellationToken.None);
        Assert.ThrowsExactly<TelegramAccountConflictException>(() => Delete(account, account.Name, owner));
        var disconnected = archive.TrySaveTelegramAuthorization(account, account.Authorization with
        {
            Registration = null, Phase = new TelegramAccountPhase.Disconnected(),
        })!;
        Assert.IsNotNull(disconnected);
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime),
            (_, _) => new WorkspaceAccess(WorkspaceRole.Reader, 1, [first.AccountId]));
        var reader = access.ResolvePrincipal(PrincipalFixture.Authorize(access));
        Assert.ThrowsExactly<KeyNotFoundException>(() => Delete(disconnected, disconnected.Name, reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => Delete(disconnected, disconnected.Name, PrincipalFixture.Local(WorkspaceB)));
        Assert.ThrowsExactly<ArgumentException>(() => Delete(disconnected, "Wrong account name", owner));
        Assert.ThrowsExactly<TelegramAccountConflictException>(() => Delete(account, account.Name, owner));
        Assert.IsNotEmpty(fixture.Reader.History(owner, first, anchor, null).Revisions);

        var selection = new ChatExportSelection(ChatExportFormat.Json, null, null, "UTC");
        var openReceipt = exports.Stage(owner, first, anchor.Chat, selection, CancellationToken.None);
        using (exports.Take(owner, first, anchor.Chat, openReceipt.Id))
            Assert.ThrowsExactly<TelegramAccountConflictException>(() => Delete(disconnected, disconnected.Name, owner));
        var oldReceipt = exports.Stage(owner, first, anchor.Chat, selection, CancellationToken.None);
        var otherReceipt = exports.Stage(owner, second, secondChat, selection, CancellationToken.None);

        platform.PinFailure = new IOException("Synthetic media volume is temporarily unavailable.");
        Assert.AreEqual(ArchiveErasureResult.CleanupPending, Delete(disconnected, disconnected.Name, owner));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.History(owner, first, anchor, null));
        Assert.ThrowsExactly<KeyNotFoundException>(() => exports.Check(owner, first, anchor.Chat, oldReceipt.Id));
        exports.Check(owner, second, secondChat, otherReceipt.Id);
        Assert.IsEmpty(archive.ReadTelegramCatalog(first, 0, "").Chats);
        Assert.AreEqual("pebble from Other archive", fixture.Reader.Timeline(owner, second, secondChat,
            new(ReaderTimelinePage.Latest)).Rows.Single().Text);
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Root, "media", "originals", original.Key.Value)));

        var pending = archive.ReadTelegramSetup(WorkspaceA).Accounts.Single(item => item.Scope == first);
        Assert.IsTrue(pending.ErasurePending);
        Assert.ThrowsExactly<TelegramAccountConflictException>(() => Delete(disconnected, disconnected.Name, owner));
        Assert.IsNull(archive.TrySaveTelegramAuthorization(pending, pending.Authorization with
        {
            Registration = archive.ReadTelegramRegistration(WorkspaceA), Phase = new TelegramAccountPhase.Requesting(),
        }));
        platform.PinFailure = null;
        var reopenedStore = LocalMediaStore.Open(fixture.Root, archive.Identity, create: false, platform);
        var retry = new ArchiveErasure(archive, reopenedStore, exports);
        Assert.AreEqual(ArchiveErasureResult.Complete,
            retry.Delete(owner, first, pending.Authorization.Revision, pending.Name, CancellationToken.None));
        Assert.IsFalse(archive.ReadTelegramAccount(first)!.ErasurePending);
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Root, "media", "staging", original.Key.Value)));
        Assert.IsFalse(File.Exists(Path.Combine(fixture.Root, "media", "originals", original.Key.Value)));
        using var otherFile = reopenedStore.OpenPublishedOriginal(unrelated, sample.Bytes.Length);
        var stillThere = new byte[sample.Bytes.Length];
        otherFile.ReadVerified(chunk, stillThere);
        CollectionAssert.AreEqual(sample.Bytes, stillThere);
    }

    [TestMethod]
    public async Task OfflineExportPackagesVerifiedMediaAndPortablePagesWithEscapedContent()
    {
        using var fixture = new ArchiveFixture();
        var file = fixture.CaptureOfflineExportFixture();
        var writer = fixture.ExportWriter(originals: file.Store, offlinePageSize: 2);
        var grant = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var selection = new ChatExportSelection(ChatExportFormat.HtmlZip, null, null, "UTC");
        using var prepared = new PreparedChatExports(writer, fixture.Root);
        var options = prepared.Options(grant, scope, fixture.FirstChat);
        CollectionAssert.AreEqual(new[] { ChatExportFormat.Json, ChatExportFormat.HtmlZip }, options.Formats.ToArray());
        Assert.AreEqual(100_000, options.MessageLimit);
        Assert.AreEqual(2L * 1024 * 1024 * 1024, options.ZipByteLimit);
        var receipt = prepared.Stage(grant, scope, fixture.FirstChat, selection, CancellationToken.None);
        Assert.AreEqual(ChatExportFormat.HtmlZip, receipt.Format);
        Assert.AreEqual($"chat-{fixture.FirstChat}.zip", receipt.FileName);
        using var output = new MemoryStream();
        using (var download = prepared.Take(grant, scope, fixture.FirstChat, receipt.Id))
            await download.DeliverAsync(grant, output, CancellationToken.None);
        using var zip = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
        var index = ReadZipText(zip, "index.html");
        StringAssert.Contains(index, "href=\"page-0001.html\"");
        StringAssert.Contains(index, "href=\"page-0003.html\"");
        var page1 = ReadZipText(zip, "page-0001.html");
        Assert.IsTrue(page1.Contains("Original bytes were not captured", StringComparison.Ordinal));
        StringAssert.Contains(page1, "Acoustic packing list.");
        var page2 = ReadZipText(zip, "page-0002.html");
        StringAssert.Contains(page2, $"page-0001.html#chat-{fixture.FirstChat}-message-18");
        StringAssert.Contains(page2, "Reply target is outside this export or was not captured.");
        StringAssert.Contains(page2, "<strong>&lt;script&gt;</strong>");
        StringAssert.Contains(page2, "Captured location");
        StringAssert.Contains(page2, "Contact");
        StringAssert.Contains(page2, "Reactions observed");
        Assert.IsFalse(page2.Contains("<script>", StringComparison.Ordinal));
        var mediaPath = $"media/{file.Recording.Value}.png";
        StringAssert.Contains(page2, $"src=\"{mediaPath}\"");
        var image = zip.GetEntry(mediaPath);
        Assert.IsNotNull(image);
        using var media = image.Open();
        using var bytes = new MemoryStream();
        await media.CopyToAsync(bytes);
        CollectionAssert.AreEqual(file.Bytes, bytes.ToArray());
        Assert.IsFalse(zip.Entries.Any(entry => entry.FullName.Contains("..", StringComparison.Ordinal)));
        StringAssert.Contains(ReadZipText(zip, "page-0003.html"), "Poll results observed");
    }

    [TestMethod]
    public void OfflineExportLinksExplicitRepliesWithinAVerifiedMigrationAndSelectedDates()
    {
        using var fixture = new ArchiveFixture();
        long successor = fixture.CaptureCardChangesAndMigration();
        fixture.CaptureMigrationExportReplies();
        var writer = fixture.ExportWriter(originals: fixture.CreateBinaryStore(), offlinePageSize: 2);
        var grant = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;

        string Page(ChatExportSelection selection, string path)
        {
            using var output = new MemoryStream();
            writer.Write(grant, scope, successor, selection, output, CancellationToken.None, fixture.Root);
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            return ReadZipText(zip, path);
        }

        var all = new ChatExportSelection(ChatExportFormat.HtmlZip, null, null, "UTC");
        string migrationReply = Page(all, "page-0003.html");
        StringAssert.Contains(migrationReply, $"href=\"page-0001.html#chat-{fixture.FirstChat}-message-17\"");
        StringAssert.Contains(migrationReply, "Captured before the move");
        string otherReplies = Page(all, "page-0004.html");
        StringAssert.Contains(otherReplies, $"href=\"page-0003.html#chat-{successor}-message-17\"");
        StringAssert.Contains(otherReplies, "Reply target is outside this export or was not captured.");

        var today = DateOnly.FromDateTime(fixture.DashboardTime.UtcDateTime);
        string filtered = Page(all with { From = today, Through = today }, "page-0001.html");
        StringAssert.Contains(filtered, "Captured before the move");
        StringAssert.Contains(filtered, "Reply target is outside this export or was not captured.");
        Assert.IsFalse(filtered.Contains("Go to replied message", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ExportIncludesExactlyTheSelectedShortDayInTheViewerTimeZone()
    {
        using var fixture = new ArchiveFixture();
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var start = new DateTimeOffset(2024, 3, 10, 5, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        long end = start + (23 * 60 * 60);
        var boundaries = new[] { start - 1, start, end - 1, end };
        fixture.CommitFixtures(boundaries.Select((sent, index) => (CaptureInput)new MessageObservation(peer, 18 + index,
            new SourceTransition(0, 3 + index), [(byte)(18 + index)], new PresentMessage($"Synthetic date boundary {index}", [], SentAt: sent)))
            .ToArray());
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var date = new DateOnly(2024, 3, 10);
        var selection = new ChatExportSelection(ChatExportFormat.Json, date, date, "America/New_York");
        var writer = fixture.ExportWriter(originals: fixture.CreateBinaryStore());
        using var jsonBytes = new MemoryStream();
        writer.Write(owner, scope, fixture.FirstChat, selection, jsonBytes, CancellationToken.None, fixture.Root);
        jsonBytes.Position = 0;
        using var json = JsonDocument.Parse(jsonBytes);
        Assert.AreEqual("America/New_York", json.RootElement.GetProperty("archive").GetProperty("zone").GetString());
        CollectionAssert.AreEqual(new[] { start, end - 1 }, json.RootElement.GetProperty("messages").EnumerateArray()
            .Select(row => row.GetProperty("message").GetProperty("sent_at").GetInt64()).ToArray());

        using var htmlBytes = new MemoryStream();
        writer.Write(owner, scope, fixture.FirstChat, selection with { Format = ChatExportFormat.HtmlZip },
            htmlBytes, CancellationToken.None, fixture.Root);
        using var zip = new ZipArchive(htmlBytes, ZipArchiveMode.Read);
        string page = ReadZipText(zip, "page-0001.html");
        StringAssert.Contains(page, "Synthetic date boundary 1");
        StringAssert.Contains(page, "Synthetic date boundary 2");
        Assert.IsFalse(page.Contains("Synthetic date boundary 0", StringComparison.Ordinal));
        Assert.IsFalse(page.Contains("Synthetic date boundary 3", StringComparison.Ordinal));
    }

    [TestMethod]
    public void OfflineExportKeepsCrossingSpoilerTextInsideItsDisclosure()
    {
        using var fixture = new ArchiveFixture();
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var message = new MessageObservation(peer, 18, new SourceTransition(0, 3), [2],
            new PresentMessage("Before secret-proof after", [], Entities: [new(ArchivedTextKind.Bold, 0, 12), new(ArchivedTextKind.Spoiler, 7, 12)]));
        fixture.CommitFixtures([message]);
        using var output = new MemoryStream();
        fixture.ExportWriter(originals: fixture.CreateBinaryStore()).Write(PrincipalFixture.Local(WorkspaceA), fixture.First.Scope, fixture.FirstChat,
            new(ChatExportFormat.HtmlZip, null, null, "UTC"), output, CancellationToken.None, fixture.Root);
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);

        StringAssert.Contains(ReadZipText(zip, "page-0001.html"),
            "<strong>Before </strong><details><summary>Spoiler</summary><strong>secre</strong>t-proof</details> after");
    }

    [TestMethod]
    [DataRow("mp3", "audio", "Audio")]
    [DataRow("m4a", "audio", "Audio")]
    [DataRow("webm", "video", "Video")]
    [DataRow("bin", "", "Files")]
    public void OfflineExportUsesVerifiedTypesForLocalPlaybackAndMediaSelection(string suffix, string player, string category)
    {
        using var fixture = new ArchiveFixture();
        byte[] sample = suffix switch
        {
            "mp3" => [0xff, 0xfb, 0x90, 0x64],
            "m4a" => "\0\0\0\u0018ftypM4A "u8.ToArray(),
            "webm" => [0x1a, 0x45, 0xdf, 0xa3, 0x87, 0x42, 0x82, 0x84, 0x77, 0x65, 0x62, 0x6d],
            _ => "<!doctype html><script>synthetic</script>"u8.ToArray(),
        };
        var original = fixture.CaptureOfflineExportFixture(sample: (sample,
            new(CapturedMediaKind.Document, 98, "application/octet-stream", "../untrusted.html", sample.Length,
                ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.File)));
        var writer = fixture.ExportWriter(originals: original.Store);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var selection = new ChatExportSelection(ChatExportFormat.HtmlZip, null, null, "UTC", [Enum.Parse<ChatExportMediaCategory>(category)]);
        string member = $"media/{original.Recording.Value}.{suffix}";
        foreach (bool embed in new[] { true, false })
        {
            using var output = new MemoryStream();
            writer.Write(owner, scope, fixture.FirstChat, selection with { EmbedPlayback = embed },
                output, CancellationToken.None, fixture.Root);
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            string markup = ReadZipText(zip, "page-0001.html");
            var entry = zip.GetEntry(member);
            Assert.IsNotNull(entry);
            using var archived = entry.Open();
            using var verified = new MemoryStream();
            archived.CopyTo(verified);
            CollectionAssert.AreEqual(sample, verified.ToArray());
            StringAssert.Contains(markup, $"href=\"{member}\"");
            Assert.AreEqual(embed && player.Length > 0, markup.Contains($"<{player} controls preload=\"none\" src=\"{member}\"", StringComparison.Ordinal));
            if (player.Length == 0)
                StringAssert.Contains(markup, $"<a download href=\"{member}\"");
            Assert.IsFalse(markup.Contains("<script>", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void OfflineExportReadsTheVerifiedOriginalFromTheGenerationSnapshot()
    {
        using var fixture = new ArchiveFixture();
        var file = fixture.CaptureOfflineExportFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var writer = fixture.ExportWriter(originals: file.Store);
        var selection = new ChatExportSelection(ChatExportFormat.HtmlZip, null, null, "UTC");
        string member = $"media/{file.Recording.Value}.png";
        using var frozen = new OnWriteStream(() => fixture.MarkOriginalDamaged(file.Recording));

        writer.Write(owner, scope, fixture.FirstChat, selection, frozen, CancellationToken.None, fixture.Root);

        using (var first = new ZipArchive(frozen, ZipArchiveMode.Read, leaveOpen: true))
        {
            var attachment = first.GetEntry(member);
            Assert.IsNotNull(attachment);
            using var source = attachment.Open();
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            CollectionAssert.AreEqual(file.Bytes, bytes.ToArray());
        }
        using var current = new MemoryStream();
        writer.Write(owner, scope, fixture.FirstChat, selection, current, CancellationToken.None, fixture.Root);
        using var next = new ZipArchive(current, ZipArchiveMode.Read);
        Assert.IsNull(next.GetEntry(member));
        StringAssert.Contains(ReadZipText(next, "page-0001.html"), "Archive copy needs integrity repair");
    }

    [TestMethod]
    public void OfflineExportReportsOmissionsAndDoesNotPublishOversizedOrCanceledFiles()
    {
        using var fixture = new ArchiveFixture();
        var file = fixture.CaptureOfflineExportFixture();
        var grant = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var selection = new ChatExportSelection(ChatExportFormat.HtmlZip, null, null, "UTC");
        var writer = fixture.ExportWriter(originals: file.Store);
        using var filtered = new MemoryStream();
        writer.Write(grant, scope, fixture.FirstChat, selection with { MaxFileBytes = 1, EmbedPlayback = false },
            filtered, CancellationToken.None, fixture.Root);
        using (var zip = new ZipArchive(filtered, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.IsNull(zip.GetEntry($"media/{file.Recording.Value}.png"));
            StringAssert.Contains(ReadZipText(zip, "page-0001.html"), "Exceeds the selected per-file size limit");
        }
        using var linked = new MemoryStream();
        writer.Write(grant, scope, fixture.FirstChat, selection with { EmbedPlayback = false }, linked, CancellationToken.None, fixture.Root);
        using (var zip = new ZipArchive(linked, ZipArchiveMode.Read, leaveOpen: true))
        {
            var html = ReadZipText(zip, "page-0001.html");
            StringAssert.Contains(html, $"href=\"media/{file.Recording.Value}.png\"");
            Assert.IsFalse(html.Contains("<img ", StringComparison.Ordinal));
        }

        file.Store.Missing = true;
        using var missing = new MemoryStream();
        writer.Write(grant, scope, fixture.FirstChat, selection, missing, CancellationToken.None, fixture.Root);
        using (var zip = new ZipArchive(missing, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.IsNull(zip.GetEntry($"media/{file.Recording.Value}.png"));
            StringAssert.Contains(ReadZipText(zip, "page-0001.html"), "Original is missing from the archive volume");
        }

        using var tiny = new PreparedChatExports(fixture.ExportWriter(originals: file.Store, zipLimit: 500), fixture.Root);
        Assert.AreEqual(500L, tiny.Options(grant, scope, fixture.FirstChat).ZipByteLimit);
        var error = Assert.ThrowsExactly<ChatExportLimitException>(() =>
            tiny.Stage(grant, scope, fixture.FirstChat, selection, CancellationToken.None));
        StringAssert.Contains(error.Message, "Narrow the date range or media selection");
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            tiny.Stage(grant, scope, fixture.FirstChat, selection, new CancellationToken(true)));
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(fixture.Root, "viewer-exports")));
    }

    private static string ReadZipText(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        Assert.IsNotNull(entry);
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    [TestMethod]
    public async Task LocationMapDownloadsFollowSelectionAndRemainAttachedToTheirObservation()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        var observations = Enumerable.Range(0, 3).Select(index =>
        {
            var message = new TL.Message
            {
                id = 19, peer_id = new TL.PeerChat { chat_id = 99 }, message = "Synthetic position",
                date = DateTime.UnixEpoch.AddDays(2), edit_date = DateTime.UnixEpoch.AddDays(2).AddSeconds(index),
                media = new TL.MessageMediaGeoLive
                {
                    geo = new TL.GeoPoint { lat = 12 + index, lon = -24, access_hash = 231 }, period = 900,
                },
            };
            return mapper.MapMessage(message, new SourceTransition(0, 3 + index), _ => null);
        }).ToArray();
        fixture.CommitFixtures(observations);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aQ4cAAAAASUVORK5CYII=");
        var mapFile = Path.Combine(fixture.Root, "synthetic-map.png");
        await File.WriteAllBytesAsync(mapFile, bytes);
        var source = new FixtureTelegramMaps(mapFile, 19);
        var store = fixture.CreateBinaryStore();

        Assert.IsFalse(await fixture.DownloadOriginalAsync(fixture.SetFixtureChatSelection(false), source, store));
        Assert.IsEmpty(source.RequestedCoordinates);
        var approved = fixture.SetFixtureChatSelection(true);
        int steps = 0;
        while (steps < 20 && await fixture.DownloadOriginalAsync(approved, source, store))
            steps++;
        Assert.IsLessThan(20, steps);
        CollectionAssert.AreEqual(new[] { 12d, 13d, 14d }, source.RequestedCoordinates.ToArray());

        var history = fixture.Reader.History(principal, scope, anchor, null).Revisions;
        CollectionAssert.AreEqual(new[] { 12d, 13d, 14d },
            history.Select(row => ((ArchivedMessageDetail.Location)row.Detail!).Latitude!.Value).ToArray());
        var media = history.Select(row => row.Media.Single(asset =>
            asset.Position == ((ArchivedMessageDetail.Location)row.Detail!).MapPosition)).ToArray();
        Assert.HasCount(3, media.Select(item => item.Id).Distinct().ToArray());
        Assert.AreEqual(ReaderMediaAvailability.Available, media[0].State);
        Assert.AreEqual(ReaderMediaAvailability.Available, media[1].State);
        Assert.AreEqual(ReaderMediaAvailability.Unavailable, media[2].State);
        var latest = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows.Single(row => row.Anchor == anchor);
        var point = (ArchivedMessageDetail.Location)latest.Detail!;
        Assert.AreEqual(14d, point.Latitude);
        Assert.AreEqual(media[2].Id, latest.Media.Single(asset => asset.Position == point.MapPosition).Id);
        Assert.IsNotNull(latest.EarlierMap);
        Assert.AreEqual(media[1].Id, latest.EarlierMap.Media);
        Assert.AreEqual(13d, latest.EarlierMap.Latitude);
        Assert.AreEqual(-24d, latest.EarlierMap.Longitude);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddDays(2).AddSeconds(1).ToUnixTimeSeconds(), latest.EarlierMap.PositionAt);
        Assert.IsTrue(fixture.Reader.Timeline(PrincipalFixture.Local(WorkspaceB), fixture.Second.Scope, fixture.SecondChat,
            new(ReaderTimelinePage.Latest)).Rows.All(row => row.EarlierMap is null));
        var originals = fixture.MapOriginals(store);
        var earlier = originals.Locate(principal, scope, new(latest.EarlierMap.Media), anchor);
        Assert.IsNotNull(earlier);
        using var file = originals.Open(principal, earlier);
        byte[] retained = new byte[bytes.Length];
        file.ReadBlock(principal, 0, retained);
        CollectionAssert.AreEqual(bytes, retained);

        var mapped = (MessageObservation)observations[^1];
        var present = (PresentMessage)mapped.State;
        fixture.CommitFixtures([mapped with
        {
            Transition = new(0, 6), SourceIdentity = [42],
            State = present with
            {
                EditedAt = present.EditedAt + 1, Media = [],
                Detail = point with { Latitude = null, Longitude = null, MapPosition = null, MapPositionAt = null },
            },
        }], approved, previousReceipt: 2);
        var withoutMap = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor == anchor);
        Assert.IsNull(((ArchivedMessageDetail.Location)withoutMap.Detail!).MapPosition);
        Assert.AreEqual(latest.EarlierMap, withoutMap.EarlierMap);
    }

    [TestMethod]
    public async Task OrdinaryLocationsAndVenuesKeepTheirOwnPolicyAdmittedMapAttachments()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        var sent = DateTimeOffset.UnixEpoch.AddDays(2);
        var point = new TL.GeoPoint
        {
            lat = 12, lon = -24, access_hash = 231, flags = TL.GeoPoint.Flags.has_accuracy_radius, accuracy_radius = 15,
        };
        var venue = new TL.GeoPoint { lat = 13, lon = -24, access_hash = 232 };
        CaptureInput Map(int message, TL.MessageMedia media) => mapper.MapMessage(new TL.Message
        {
            id = message, peer_id = new TL.PeerChat { chat_id = 99 }, message = "", date = sent.UtcDateTime, media = media,
        }, new(0, message - 16), _ => null);
        fixture.CommitFixtures([
            Map(19, new TL.MessageMediaGeo { geo = point }),
            Map(20, new TL.MessageMediaVenue
            {
                geo = venue, title = "Synthetic studio", address = "Synthetic address",
                provider = "synthetic", venue_id = "test", venue_type = "studio",
            }),
        ]);
        byte[] bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aQ4cAAAAASUVORK5CYII=");
        string mapFile = Path.Combine(fixture.Root, "synthetic-places.png");
        await File.WriteAllBytesAsync(mapFile, bytes);
        var store = fixture.CreateBinaryStore();
        var source = new FixtureTelegramMaps(mapFile, 19, 20);
        Assert.IsFalse(await fixture.DownloadOriginalAsync(fixture.SetFixtureChatSelection(false), source, store));
        Assert.IsEmpty(source.RequestedCoordinates);
        var selected = fixture.SetFixtureChatSelection(true);
        int steps = 0;
        while (steps < 16 && await fixture.DownloadOriginalAsync(selected, source, store))
            steps++;
        Assert.IsLessThan(16, steps);
        CollectionAssert.AreEqual(new[] { 12d, 13d }, source.RequestedCoordinates.ToArray());

        var rows = fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows;
        var originals = fixture.MapOriginals(store);
        foreach (var (message, location) in new[] { (19, point), (20, venue) })
        {
            var row = rows.Single(row => row.Anchor.Message == message);
            var detail = (ArchivedMessageDetail.Location)row.Detail!;
            Assert.IsFalse(detail.Live);
            Assert.AreEqual(location.lat, detail.Latitude);
            Assert.AreEqual(location.lon, detail.Longitude);
            Assert.AreEqual(sent.ToUnixTimeSeconds(), detail.MapPositionAt);
            Assert.AreEqual(message == 19 ? 15 : (int?)null, detail.AccuracyMeters);
            Assert.AreEqual(message == 20 ? "Synthetic studio" : null, detail.Venue);
            Assert.AreEqual(message == 20 ? "Synthetic address" : null, detail.Address);
            Assert.IsNull(row.EarlierMap);
            var media = row.Media.Single(item => item.Position == detail.MapPosition);
            Assert.AreEqual(ReaderMediaAvailability.Available, media.State);
            var original = originals.Locate(owner, scope, new(media.Id), row.Anchor);
            Assert.IsNotNull(original);
            using var file = originals.Open(owner, original);
            byte[] read = new byte[bytes.Length];
            file.ReadBlock(owner, 0, read);
            CollectionAssert.AreEqual(bytes, read);
            Assert.ThrowsExactly<KeyNotFoundException>(() => originals.Locate(PrincipalFixture.Local(WorkspaceB), scope, new(media.Id), row.Anchor));
        }
    }

    private sealed class FixtureTelegramMaps(string mapFile, params int[] messages) : ITelegramOriginalSource
    {
        internal List<double> RequestedCoordinates { get; } = [];

        public async Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Assert.AreEqual(0L, offset);
            Assert.Contains(request.Message, messages);
            var location = TelegramOriginalLocation.Read(request.ProtectedReference.ToArray());
            Assert.AreEqual(0, location.DataCenter);
            Assert.IsInstanceOfType<TL.InputWebFileGeoPointLocation>(location.Location);
            var map = (TL.InputWebFileGeoPointLocation)location.Location;
            Assert.AreEqual(480, map.w);
            Assert.AreEqual(270, map.h);
            var coordinates = (TL.InputGeoPoint)map.geo_point;
            RequestedCoordinates.Add(coordinates.lat);
            if (coordinates.lat == 14)
                throw new TelegramOriginalUnavailableException();
            return new(await File.ReadAllBytesAsync(mapFile), true, request.ProtectedReference);
        }
    }

    [TestMethod]
    public async Task RecoveringOlderDetailsAddsVerifiedContextAndReportsMissingOrChangedSourceRecords()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var chat = fixture.FirstChat;
        var placeholder = new CapturedMedia(CapturedMediaKind.Other, null, null, null, null);
        var initial = new PresentMessage("Synthetic previous content", [placeholder], SentAt: 110);
        var edited = initial with { EditedAt = 120 };
        MessageObservation Capture(int id, PresentMessage value) =>
            new(peer, id, new SourceTransition(0, id - 16), [(byte)id], value);
        var described = placeholder with { DisplayKind = ArchivedMediaKind.Other, Width = 20, Height = 10 };
        fixture.CommitFixtures([Capture(19, initial with { Media = [placeholder, described] }), Capture(20, initial),
            Capture(21, initial), Capture(22, edited),
            Capture(23, initial with { Media = [described] })]);
        var recovery = fixture.DetailRecovery();
        var historyBefore = fixture.Reader.History(principal, scope, new(chat, 19), null);
        var source = new FixtureDetailSource(peer,
        [
            Capture(19, initial with { Detail = new ArchivedMessageDetail.Poll("Recovered question", false, false, [new("yes", "Yes")], null) }),
            Capture(21, initial with { Body = "Changed by source" }),
            Capture(22, edited),
        ]);

        Assert.ThrowsExactly<KeyNotFoundException>(() => recovery.Queue(PrincipalFixture.Local(WorkspaceB), scope, chat, new()));
        var queued = recovery.Queue(principal, scope, chat, new());
        Assert.AreEqual(4, queued.Requested);
        Assert.AreEqual(queued.Job, recovery.Queue(principal, scope, chat, new()).Job);
        Assert.IsTrue(await recovery.ReceiveAsync(AccessAdmission.ResolveRuntime(fixture.First), fixture.First, source));
        CollectionAssert.AreEqual(new[] { 22, 21, 20, 19 }, source.Requested.ToArray());
        var report = recovery.Status(principal, scope, chat).Report!;
        Assert.AreEqual(ArchiveJobStatus.Complete, report.Status);
        CollectionAssert.AreEqual(new[]
        {
            new DetailRecoveryItem(22, DetailRecoveryOutcome.EditUnverified),
            new DetailRecoveryItem(21, DetailRecoveryOutcome.SourceChanged),
            new DetailRecoveryItem(20, DetailRecoveryOutcome.Unavailable),
            new DetailRecoveryItem(19, DetailRecoveryOutcome.Recovered),
        }, report.Items.ToArray());
        var timeline = fixture.Reader.Timeline(principal, scope, chat, new(ReaderTimelinePage.Latest));
        var row = timeline.Rows.Single(row => row.Anchor.Message == 19);
        Assert.IsTrue(row.DetailRecovered);
        Assert.AreEqual("Recovered question", ((ArchivedMessageDetail.Poll)row.Detail!).Question);
        Assert.AreEqual(20, row.Media.Single().Width);
        Assert.HasCount(1, timeline.Rows.Single(row => row.Anchor.Message == 23).Media);
        var gallery = fixture.Reader.Media(principal, scope, chat, null);
        Assert.AreEqual(20, gallery.Items.Single(item => item.Anchor.Message == 19).Media.Width);
        Assert.IsTrue(gallery.Items.Any(item => item.Anchor.Message == 20));
        Assert.AreEqual(120L, timeline.Rows.Single(row => row.Anchor.Message == 22).EditedAt);
        var historyAfter = fixture.Reader.History(principal, scope, new(chat, 19), null);
        Assert.AreEqual(JsonSerializer.Serialize(historyBefore), JsonSerializer.Serialize(historyAfter));
        Assert.AreEqual(3, recovery.Queue(principal, scope, chat, new()).Requested);
        Assert.IsTrue(await recovery.ReceiveAsync(AccessAdmission.ResolveRuntime(fixture.First), fixture.First, source));
        CollectionAssert.AreEqual(new[] { 22, 21, 20 }, source.Requested.ToArray());
    }

    [TestMethod]
    public async Task RecoveryChecksProtectedLegacyCardEvidenceWithoutReplacingTheOriginalObservations()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var evidence = new CapturedMedia(CapturedMediaKind.Other, null, null, null, null, ProtectedMetadata: [0x70, 0x11]);
        var legacy = new PresentMessage("Synthetic legacy card", [evidence], SentAt: 110);
        MessageObservation Capture(int message, ArchivedMessageDetail? detail = null) =>
            new(peer, message, new SourceTransition(0, message - 16), [(byte)message], legacy with { Detail = detail });
        fixture.CommitFixtures([Capture(19), Capture(20), Capture(21), Capture(22)]);
        var historical = Enumerable.Range(19, 4).ToDictionary(message => message,
            message => JsonSerializer.Serialize(fixture.Reader.History(owner, scope, new(chat, message), null)));
        var source = new FixtureDetailSource(peer, [
            Capture(19, new ArchivedMessageDetail.Poll("Synthetic question", false, false, [new("a", "Answer")], null)),
            Capture(20, new ArchivedMessageDetail.Location(false, 12, -24, 15, null, "Synthetic place", "Synthetic address")),
            Capture(21, new ArchivedMessageDetail.Contact("Synthetic", "Contact", "+15550100200", null)),
        ]);

        var recovery = fixture.DetailRecovery();
        Assert.AreEqual(4, recovery.Queue(owner, scope, chat, new()).Requested);
        Assert.IsTrue(await recovery.ReceiveAsync(AccessAdmission.ResolveRuntime(fixture.First), fixture.First, source));
        CollectionAssert.AreEqual(new[] { 22, 21, 20, 19 }, source.Requested.ToArray());
        var report = recovery.Status(owner, scope, chat).Report!;
        CollectionAssert.AreEqual(new[]
        {
            new DetailRecoveryItem(22, DetailRecoveryOutcome.Unavailable),
            new DetailRecoveryItem(21, DetailRecoveryOutcome.Recovered),
            new DetailRecoveryItem(20, DetailRecoveryOutcome.Recovered),
            new DetailRecoveryItem(19, DetailRecoveryOutcome.Recovered),
        }, report.Items.ToArray());

        var timeline = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest)).Rows
            .ToDictionary(message => message.Anchor.Message);
        Assert.IsInstanceOfType<ArchivedMessageDetail.Poll>(timeline[19].Detail);
        Assert.IsInstanceOfType<ArchivedMessageDetail.Location>(timeline[20].Detail);
        Assert.IsInstanceOfType<ArchivedMessageDetail.Contact>(timeline[21].Detail);
        Assert.IsNull(timeline[22].Detail);
        foreach (var (message, before) in historical)
            Assert.AreEqual(before, JsonSerializer.Serialize(fixture.Reader.History(owner, scope, new(chat, message), null)));
        Assert.AreEqual(1, recovery.Queue(owner, scope, chat, new()).Requested);
    }

    [TestMethod]
    public async Task RecoveryCompletesPartialPollVenueAndContactWithoutChangingCapturedFacts()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var chat = fixture.FirstChat;
        MessageObservation Captured(int id, ArchivedMessageDetail detail) =>
            new(peer, id, new SourceTransition(0, id - 16), [(byte)id],
                new PresentMessage("", [], SentAt: 110, Detail: detail, PollId: detail is ArchivedMessageDetail.Poll ? 1234 : null));
        var poll = new ArchivedMessageDetail.Poll("Original question", null, false, [], new PollResultsSnapshot(1, []));
        var venue = new ArchivedMessageDetail.Location(false, 45, 24, 15, null, "Original venue", null);
        var contact = new ArchivedMessageDetail.Contact("Original name", null, null, null);
        fixture.CommitFixtures([Captured(19, poll), Captured(20, venue), Captured(21, contact), Captured(22, venue)]);
        var recovery = fixture.DetailRecovery();
        var source = new FixtureDetailSource(peer, [
            Captured(19, poll with { Question = "Spurious updated question", Choices = [new("a", "One")], Results = new(2, []) }),
            Captured(20, venue with { Address = "Synthetic address", Venue = "Spurious updated name", MapPosition = 0 }),
            Captured(21, contact with { First = "Spurious updated name", Phone = "+15550100200" }),
            Captured(22, venue with { Latitude = 46, Address = "Different position" }),
        ]);

        Assert.AreEqual(4, recovery.Queue(principal, scope, chat, new()).Requested);
        Assert.IsTrue(await recovery.ReceiveAsync(AccessAdmission.ResolveRuntime(fixture.First), fixture.First, source));
        var rows = fixture.Reader.Timeline(principal, scope, chat, new(ReaderTimelinePage.Latest)).Rows
            .ToDictionary(item => item.Anchor.Message);
        var recoveredPoll = (ArchivedMessageDetail.Poll)rows[19].Detail!;
        Assert.AreEqual(poll.Question, recoveredPoll.Question);
        Assert.AreEqual("One", recoveredPoll.Choices.Single().Text);
        Assert.AreEqual(1, recoveredPoll.Results?.Total);
        Assert.IsTrue(rows[19].PollHistoryAvailable);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), rows[19].DetailRecoveredAt);
        var recoveredVenue = (ArchivedMessageDetail.Location)rows[20].Detail!;
        Assert.AreEqual(venue.Venue, recoveredVenue.Venue);
        Assert.AreEqual("Synthetic address", recoveredVenue.Address);
        Assert.IsNull(recoveredVenue.MapPosition);
        var recoveredContact = (ArchivedMessageDetail.Contact)rows[21].Detail!;
        Assert.AreEqual(contact.First, recoveredContact.First);
        Assert.AreEqual("+15550100200", recoveredContact.Phone);
        Assert.IsFalse(rows[22].DetailRecovered);
        Assert.IsNull(((ArchivedMessageDetail.Location)rows[22].Detail!).Address);
        Assert.AreEqual(venue, fixture.Reader.History(principal, scope, new(chat, 20), null).Revisions.Single().Detail);
    }

    [TestMethod]
    public async Task RecoveryAddsAServicePhotoOnlyWhenTheOriginalEventMatches()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var chat = fixture.FirstChat;
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 0xff, 0xd9];
        MessageObservation Photo(int message, long photo, SourceTransition? transition) =>
            (MessageObservation)mapper.MapMessage(new TL.MessageService
            {
                id = message, peer_id = new TL.PeerChat { chat_id = peer.Id }, date = fixture.DashboardTime.UtcDateTime,
                action = new TL.MessageActionChatEditPhoto
                {
                    photo = new TL.Photo { id = photo, access_hash = 1, dc_id = 2, file_reference = [3],
                        sizes = [new TL.PhotoSize { type = "x", w = 640, h = 360, size = jpeg.Length }] },
                },
            }, transition, _ => "Captured actor");
        MessageObservation Legacy(MessageObservation row) => row with { State = ((PresentMessage)row.State) with { Media = [] } };
        var first = Photo(19, 97, new(0, 3));
        var different = Photo(20, 98, new(0, 4));
        fixture.CommitFixtures([Legacy(first), Legacy(different)]);
        var before = fixture.Reader.History(principal, scope, new(chat, 19), null).Revisions.Single();
        var recovery = fixture.DetailRecovery();
        var source = new FixtureDetailSource(peer, [Photo(19, 97, null), Photo(20, 99, null)]);

        Assert.AreEqual(2, recovery.Queue(principal, scope, chat, new()).Requested);
        Assert.IsTrue(await recovery.ReceiveAsync(AccessAdmission.ResolveRuntime(fixture.First), fixture.First, source));

        CollectionAssert.AreEqual(new[] { new DetailRecoveryItem(20, DetailRecoveryOutcome.SourceChanged),
            new DetailRecoveryItem(19, DetailRecoveryOutcome.Recovered) }, recovery.Status(principal, scope, chat).Report!.Items.ToArray());
        var history = fixture.Reader.History(principal, scope, new(chat, 19), null);
        Assert.HasCount(2, history.Revisions);
        Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(history.Revisions[0]));
        var recovered = history.Revisions[1];
        Assert.AreEqual(recovered.Id, history.CurrentObservation);
        Assert.AreEqual(ReaderProvenance.Reconciliation, recovered.Provenance);
        Assert.IsNull(recovered.EditedAt);
        Assert.AreEqual(ArchivedMediaKind.Photo, recovered.Media.Single().Kind);
        Assert.IsEmpty(fixture.Reader.History(principal, scope, new(chat, 20), null).Revisions.Single().Media);

        var store = fixture.CreateBinaryStore();
        int steps = 0;
        var original = new FixtureChatPhoto(jpeg);
        while (steps < 6 && await fixture.DownloadOriginalAsync(fixture.First, original, store))
            steps++;
        var gallery = fixture.Reader.Media(principal, scope, chat, null, ReaderMediaCategory.Visual, null);
        var item = gallery.Items.Single();
        Assert.AreEqual(new ReaderAnchor(chat, 19), item.Anchor);
        Assert.AreEqual(ReaderMediaAvailability.Available, item.Media.State);
        Assert.AreEqual(1, recovery.Queue(principal, scope, chat, new()).Requested);

        fixture.CommitFixtures([new MessageObservation(peer, 19, new(0, 2), [1], new DeletedMessage())], previousReceipt: 2);
        var latest = fixture.Reader.Timeline(principal, scope, chat, new(ReaderTimelinePage.Latest)).Rows.Single(row => row.Anchor.Message == 19);
        Assert.IsFalse(latest.Deleted);
        Assert.AreEqual(recovered.Id, latest.Observation);
    }

    [TestMethod]
    public void OlderDetailRecoveryBoundsAndPagesTheOriginalChatsCandidates()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var principal = PrincipalFixture.Local(WorkspaceA);
        var older = new PresentMessage("Synthetic marked edit", [], SentAt: 110, EditedAt: 120);
        fixture.CommitFixtures(Enumerable.Range(100, 68).Select((message, offset) =>
            (CaptureInput)new MessageObservation(peer, message, new SourceTransition(0, 3 + offset), [(byte)message], older)).ToArray());
        var plan = fixture.DetailRecovery().Queue(principal, scope, fixture.FirstChat, new());
        Assert.AreEqual(64, plan.Requested);
        Assert.AreEqual(104, plan.NextBefore);
    }

    private sealed class FixtureDetailSource(TelegramPeer peer, IReadOnlyList<MessageObservation> response) : ITelegramDetailSource
    {
        internal ImmutableArray<int> Requested { get; private set; }

        public Task<IReadOnlyList<MessageObservation>> ReadDetailsAsync(DetailRecoveryRequest request, ImmutableArray<byte> peers)
        {
            Assert.AreEqual(peer, request.Peer);
            Requested = request.Messages;
            return Task.FromResult(response);
        }
    }

    [TestMethod]
    public async Task CustomEmojiOriginalsDeduplicateWithinTheAccountAndFollowTextAndReactionHistory()
    {
        using var fixture = new ArchiveFixture();
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        var telegramPeer = new TL.PeerChat { chat_id = 99 };
        var message = new TL.Message
        {
            id = 19, peer_id = telegramPeer, message = "🧪", date = DateTime.UnixEpoch.AddDays(2),
            entities = [new TL.MessageEntityCustomEmoji { offset = 0, length = 2, document_id = 184 }],
        };
        var observed = mapper.MapMessage(message, new SourceTransition(0, 3), _ => null);
        var reacted = mapper.MapUpdate(new TL.UpdateMessageReactions
        {
            peer = telegramPeer, msg_id = 19,
            reactions = new TL.MessageReactions
            {
                results =
                [
                    new TL.ReactionCount { reaction = new TL.ReactionCustomEmoji { document_id = 184 }, count = 4 },
                    new TL.ReactionCount { reaction = new TL.ReactionCustomEmoji { document_id = -185 }, count = 2 },
                ],
            },
        }, _ => null).Single();
        fixture.CommitFixtures([observed, reacted]);
        fixture.CommitFixtures([observed, reacted], fixture.Second);
        var source = new FixtureTelegramEmoji();
        var store = fixture.CreateBinaryStore();
        var scope = fixture.First.Scope;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var chat = fixture.FirstChat;
        var anchor = new ReaderAnchor(chat, 19);
        var pending = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest));
        Assert.IsEmpty(pending.Emoji!);
        int steps = 0;
        while (steps < 15 && await fixture.DownloadOriginalAsync(fixture.First, source, store))
            steps++;
        CollectionAssert.AreEqual(new long[] { 184, -185 }, source.Documents.ToArray());
        var timeline = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest));
        var current = timeline.Rows.Single(row => row.Anchor.Message == 19);
        Assert.IsEmpty(current.Media);
        Assert.AreEqual(4, current.Reactions!.Counts.Single(item => item.Value == "184").Count);
        var reactionEmoji = timeline.Emoji!["-185"];
        Assert.AreEqual("⭐", reactionEmoji.Fallback);
        Assert.AreEqual(ReaderCustomEmojiFormat.Image, reactionEmoji.Format);
        Assert.AreEqual(reactionEmoji, fixture.Reader.ReactionHistory(owner, scope, anchor, null).Emoji!["-185"]);
        Assert.AreEqual(timeline.Emoji["184"], fixture.Reader.History(owner, scope, anchor, null).Emoji!["184"]);
        Assert.IsEmpty(fixture.Reader.Timeline(PrincipalFixture.Local(WorkspaceB), fixture.Second.Scope, fixture.SecondChat,
            new(ReaderTimelinePage.Latest)).Emoji!);
        Assert.IsNull(fixture.MapOriginals(store).Locate(PrincipalFixture.Local(WorkspaceB), fixture.Second.Scope, new(reactionEmoji.Media)));
    }

    private sealed class FixtureTelegramEmoji : ITelegramOriginalSource
    {
        internal List<long> Documents { get; } = [];

        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Assert.AreEqual(0L, offset);
            Assert.AreEqual(CapturedMediaKind.CustomEmoji, request.Kind);
            var location = TelegramOriginalLocation.Read(request.ProtectedReference.ToArray());
            Assert.IsInstanceOfType<TL.InputDocument>(location.Location);
            Assert.AreEqual(request.SourceId, ((TL.InputDocument)location.Location).id);
            Documents.Add(request.SourceId);
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aQ4cAAAAASUVORK5CYII=");
            return Task.FromResult(new TelegramOriginalChunk(png, true, request.ProtectedReference, request.SourceId > 0 ? "🧪" : "⭐"));
        }
    }

    [TestMethod]
    public async Task OriginalVerificationRepairsUnknownDisplayMetadataAndPreservesCapturedHistory()
    {
        using var fixture = new ArchiveFixture();
        var (store, revision, bytes) = fixture.CaptureOfflineExportFixture(unknownDisplay: true);
        store.FixturePath = Path.Combine(fixture.Root, "synthetic-photo.png");
        await File.WriteAllBytesAsync(store.FixturePath, bytes);
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        var repairs = fixture.RepairOperations(store);
        var before = fixture.Reader.History(principal, scope, anchor, null);
        Assert.IsNull(fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single().Width);
        Assert.AreEqual((long)bytes.Length, fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single().Length);
        Assert.IsNull(fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single().Preview);

        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() =>
            repairs.CheckAsync(principal, scope, new(fixture.FirstChat, 20), revision, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() =>
            repairs.CheckAsync(PrincipalFixture.Local(WorkspaceB), scope, anchor, revision, CancellationToken.None));
        var result = await repairs.CheckAsync(principal, scope, anchor, revision, CancellationToken.None);
        Assert.AreEqual(new OriginalCheckResult(OriginalCheckState.Verified, bytes.Length, 1, 1, "image/png"), result);
        var updated = fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single();
        Assert.AreEqual((long)bytes.Length, updated.Length);
        Assert.AreEqual(1, updated.Width);
        Assert.AreEqual(1, updated.Height);
        Assert.IsNotNull(updated.Preview);
        var gallery = fixture.Reader.Media(principal, scope, anchor.Chat, null, ReaderMediaCategory.Visual, null);
        Assert.AreEqual(updated, gallery.Items.Single(item => item.Media.Id == revision.Value).Media);
        var after = fixture.Reader.History(principal, scope, anchor, null);
        Assert.AreEqual(JsonSerializer.Serialize(before.Revisions.Select(row => row with { Media = [] })),
            JsonSerializer.Serialize(after.Revisions.Select(row => row with { Media = [] })));
        CollectionAssert.AreEqual(before.Revisions.SelectMany(row => row.Media).Select(media => media.ComparisonKey).ToArray(),
            after.Revisions.SelectMany(row => row.Media).Select(media => media.ComparisonKey).ToArray());
    }

    [TestMethod]
    public async Task EarlierAttachmentsCanBeVerifiedThroughAuthorizedHistoryAfterAnEdit()
    {
        using var fixture = new ArchiveFixture();
        var (store, revision, bytes) = fixture.CaptureOfflineExportFixture(unknownDisplay: true);
        var scope = fixture.First.Scope;
        const int message = 19;
        var anchor = new ReaderAnchor(fixture.FirstChat, message);
        var principal = PrincipalFixture.Local(WorkspaceA);
        var earlier = fixture.Reader.History(principal, scope, anchor, null).Revisions.Single();
        fixture.CommitFixtures([new MessageObservation(new(TelegramPeerKind.Group, 99), message,
            new SourceTransition(0, 7), [5], new PresentMessage("Revised caption with no attachment", [], EditedAt: 1_700_000_001))], previousReceipt: 3);
        Assert.IsEmpty(fixture.Reader.MessageInformation(principal, scope, anchor).Media);

        using var binding = new OwnerLoopback(McpFixtureOrigin.Host, 0);
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var ownerAccess = new OwnerBrowserAccess(WorkspaceA, clock, (_, _) => new WorkspaceAccess(WorkspaceRole.Owner, 1, [scope.AccountId]));
        var readerAccess = new OwnerBrowserAccess(WorkspaceA, clock, (_, _) => new WorkspaceAccess(WorkspaceRole.Reader, 1, [scope.AccountId]));
        string ownerGrant = ownerAccess.IssueGrant();
        string readerGrant = readerAccess.IssueGrant();
        string managed = Path.Combine(fixture.Root, "media", "synthetic-original");
        store.ManagedPath = managed;
        var shell = new SyntheticDesktopShell();
        var desktop = fixture.DesktopFiles(store, shell);

        var (owner, ownerGallery, check, desktopStatus) = await ReadAndAct(ownerAccess, ownerGrant, desktop, StatusCodes.Status200OK);
        Assert.IsTrue(owner.GetProperty("can_verify_original").GetBoolean());
        Assert.IsTrue(owner.GetProperty("local_file_actions").GetBoolean());
        Assert.IsTrue(ownerGallery.GetProperty("local_file_actions").GetBoolean());
        var original = owner.GetProperty("revisions").EnumerateArray().Single(item => item.GetProperty("id").GetInt64() == earlier.Id)
            .GetProperty("media").EnumerateArray().Single();
        Assert.IsTrue(original.GetProperty("has_retained_original").GetBoolean());
        Assert.AreEqual(revision.Value, original.GetProperty("id").GetInt64());
        Assert.AreEqual(StatusCodes.Status200OK, check.Status);
        Assert.AreEqual(StatusCodes.Status200OK, desktopStatus);
        CollectionAssert.AreEqual(new (string, ArchiveOpenFormat?)[] { (managed, null) }, shell.Calls.ToArray());
        using var verification = JsonDocument.Parse(check.Body);
        Assert.AreEqual("verified", verification.RootElement.GetProperty("state").GetString());
        Assert.AreEqual((long)bytes.Length, verification.RootElement.GetProperty("length").GetInt64());

        var (reader, readerGallery, denied, deniedDesktop) = await ReadAndAct(readerAccess, readerGrant, desktop, StatusCodes.Status404NotFound);
        Assert.IsFalse(reader.TryGetProperty("can_verify_original", out _));
        Assert.IsFalse(reader.TryGetProperty("local_file_actions", out _));
        Assert.IsFalse(readerGallery.TryGetProperty("local_file_actions", out _));
        Assert.AreEqual((StatusCodes.Status404NotFound, ""), denied);
        Assert.AreEqual(StatusCodes.Status404NotFound, deniedDesktop);
        var noDesktop = await ReadAndAct(ownerAccess, ownerGrant, null);
        Assert.IsFalse(noDesktop.History.TryGetProperty("local_file_actions", out _));
        Assert.IsFalse(noDesktop.Gallery.TryGetProperty("local_file_actions", out _));
        Assert.AreEqual(StatusCodes.Status404NotFound, noDesktop.DesktopStatus);
        var retained = fixture.Reader.History(principal, scope, anchor, null).Revisions.Single(item => item.Id == earlier.Id);
        Assert.AreEqual(1, retained.Media.Single().Width);
        Assert.AreEqual(earlier.Text, retained.Text);
        store.Missing = true;
        var missing = await ReadAndAct(ownerAccess, ownerGrant, desktop);
        Assert.AreEqual(StatusCodes.Status404NotFound, missing.DesktopStatus);
        Assert.HasCount(1, shell.Calls);

        async Task<(JsonElement History, JsonElement Gallery, (int Status, string Body) Verification, int DesktopStatus)> ReadAndAct(
            OwnerBrowserAccess access, string grant, DesktopOriginals? localFiles, int? expectedOriginalStatus = null)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
            });
            await using var app = builder.Build();
            app.UseRouting();
            app.MapBrowserAccess(access, new LocalAdministrator(fixture.Metadata, access, clock), binding, fixture.Root);
            app.MapArchiveReader(access, fixture.Reader, localFiles, fixture.RepairOperations(store));
            new ArchiveMediaEndpoint(fixture.MapOriginals(store), access).Map(app);
            app.UseEndpoints(_ => { });
            var send = ((IApplicationBuilder)app).Build();
            string chatPath = $"/api/v1/reader/accounts/{scope.AccountId}/chats/{anchor.Chat}";
            string messagePath = $"{chatPath}/messages/{anchor.Message}";
            var history = await Request(HttpMethods.Get, $"{messagePath}/history");
            Assert.AreEqual(StatusCodes.Status200OK, history.Status);
            var gallery = await Request(HttpMethods.Get, $"{chatPath}/media");
            Assert.AreEqual(StatusCodes.Status200OK, gallery.Status);
            if (expectedOriginalStatus is { } status)
            {
                string originalPath = $"/api/v1/accounts/{scope.AccountId}/media/{revision.Value}";
                foreach (string method in new[] { HttpMethods.Get, HttpMethods.Head })
                {
                    foreach (string query in new[] { "", "?preview=1" })
                    {
                        var originalResponse = await Request(method, originalPath + query);
                        Assert.AreEqual(status, originalResponse.Status, $"{method} {originalPath}{query}");
                        if (status == StatusCodes.Status404NotFound)
                            Assert.AreEqual("", originalResponse.Body);
                    }
                }
            }
            string desktopPath = $"{messagePath}/media/{revision.Value}/desktop";
            if (localFiles is not null)
            {
                foreach (string invalid in new[] { "{}", "{\"action\":null}", "{\"action\":0}", "{\"action\":\"launch\"}" })
                {
                    var rejected = await Request(HttpMethods.Post, desktopPath, invalid);
                    Assert.AreEqual(StatusCodes.Status400BadRequest, rejected.Status);
                    Assert.IsFalse(rejected.Body.Contains(managed, StringComparison.Ordinal));
                }
            }
            var action = await Request(HttpMethods.Post, desktopPath, "{\"action\":\"reveal\"}");
            var response = await Request(HttpMethods.Post, $"{messagePath}/media/{revision.Value}/verify");
            using var historyJson = JsonDocument.Parse(history.Body);
            using var galleryJson = JsonDocument.Parse(gallery.Body);
            return (historyJson.RootElement.Clone(), galleryJson.RootElement.Clone(), response, action.Status);

            async Task<(int Status, string Body)> Request(string method, string target, string? json = null)
            {
                using var services = app.Services.CreateScope();
                using var body = new MemoryStream();
                using var input = new MemoryStream(json is null ? [] : Encoding.UTF8.GetBytes(json));
                var context = new DefaultHttpContext { RequestServices = services.ServiceProvider };
                context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
                context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
                context.Request.Method = method;
                int query = target.IndexOf('?');
                context.Request.Path = query < 0 ? target : target[..query];
                context.Request.QueryString = query < 0 ? QueryString.Empty : new(target[query..]);
                context.Request.Host = new(binding.Host);
                context.Request.Headers.Origin = binding.Origin;
                context.Request.Headers.Authorization = $"Bearer {grant}";
                if (json is not null)
                {
                    context.Request.ContentType = "application/json";
                    context.Request.ContentLength = input.Length;
                    context.Request.Body = input;
                }
                context.Response.Body = body;
                await send(context);
                return (context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
            }
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OriginalVerificationReadsVideoDimensionsAcrossVerifiedChunks(bool trackFitsContainer)
    {
        int metadataOffset = MediaChunk.MaximumLength - 4;
        var bytes = new byte[MediaChunk.MaximumLength * 2 + 16];
        Box(0, 24, "ftyp"u8);
        "isom"u8.CopyTo(bytes.AsSpan(8));
        "isom"u8.CopyTo(bytes.AsSpan(16));
        Box(24, 1, "mdat"u8);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(32), (ulong)(metadataOffset - 24));
        Box(metadataOffset, 108, "moov"u8);
        Box(metadataOffset + 8, trackFitsContainer ? 100 : 101, "trak"u8);
        Box(metadataOffset + 16, 92, "tkhd"u8);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(metadataOffset + 100), 640);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(metadataOffset + 104), 360);
        Box(metadataOffset + 108, bytes.Length - (metadataOffset + 108), "free"u8);

        using var fixture = new ArchiveFixture();
        var (store, revision, _) = fixture.CaptureOfflineExportFixture(unknownDisplay: true, sample: (bytes,
            new(CapturedMediaKind.Document, 98, "video/mp4", "synthetic.mp4", null, ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.Video)));
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        var result = await fixture.RepairOperations(store).CheckAsync(principal, scope, anchor, revision, CancellationToken.None);

        int? expectedWidth = trackFitsContainer ? 640 : null;
        int? expectedHeight = trackFitsContainer ? 360 : null;
        Assert.AreEqual(new OriginalCheckResult(OriginalCheckState.Verified, bytes.Length, expectedWidth, expectedHeight, "video/mp4"), result);
        var repaired = fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single();
        Assert.AreEqual(expectedWidth, repaired.Width);
        Assert.AreEqual(expectedHeight, repaired.Height);

        void Box(int offset, int length, ReadOnlySpan<byte> type)
        {
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset), length);
            type.CopyTo(bytes.AsSpan(offset + 4));
        }
    }

    [TestMethod]
    public void MediaAvailabilitySeparatesPolicyExclusionAndDownloadFailureFromStorageRepair()
    {
        using var fixture = new ArchiveFixture();
        var revision = fixture.CaptureUnfetchedAttachment();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 18);
        ReaderMedia Read() => fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single();
        Assert.AreEqual(ReaderMediaAvailability.Pending, Read().State);

        fixture.SetFixtureChatSelection(false);
        Assert.AreEqual(ReaderMediaAvailability.Filtered, Read().State);
        Assert.AreEqual(revision.Value, Read().Id);
        Assert.AreEqual(128L, Read().Length);
        fixture.SetFixtureChatSelection(true);
        fixture.SetMediaJobAvailability(revision, ArchiveJobStatus.RetryScheduled, null);
        Assert.AreEqual(ReaderMediaAvailability.RetryScheduled, Read().State);
        fixture.SetMediaJobAvailability(revision, ArchiveJobStatus.NeedsAttention, null);
        Assert.AreEqual(ReaderMediaAvailability.Failed, Read().State);
        using (var output = new MemoryStream())
        {
            fixture.ExportWriter(originals: fixture.CreateBinaryStore()).Write(principal, scope, fixture.FirstChat,
                new(ChatExportFormat.HtmlZip, null, null, "UTC"), output, CancellationToken.None, fixture.Root);
            using var zip = new ZipArchive(output, ZipArchiveMode.Read);
            StringAssert.Contains(ReadZipText(zip, "page-0001.html"), "Download failed");
        }

        fixture.SetMediaJobAvailability(revision, ArchiveJobStatus.NeedsAttention, ArchiveJobCondition.OriginalMissing);
        Assert.AreEqual(ReaderMediaAvailability.Repair, Read().State);
        Assert.AreEqual(ArchiveJobCondition.OriginalMissing, Read().Condition);
        Assert.ThrowsExactly<KeyNotFoundException>(() =>
            fixture.Reader.MessageInformation(PrincipalFixture.Local(WorkspaceB), scope, anchor));
    }

    [TestMethod]
    public async Task TelegramWebFileSizeRejectionKeepsTheAttachmentAndExplainsTheUnavailableOriginal()
    {
        using var fixture = new ArchiveFixture();
        const long length = (long)int.MaxValue + 1;
        var revision = fixture.CaptureUnfetchedAttachment(length);
        var scope = fixture.First.Scope;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var anchor = new ReaderAnchor(fixture.FirstChat, 18);
        var reader = fixture.CreateSelectedChatReader(fixture.FirstChat);
        var start = fixture.Reader.Snapshot(reader, WorkspaceA).Cursor;
        var store = new FixtureOriginalStore(MediaObjectKey.Create(), []);
        var source = new FixtureOversizedWebFile();
        Assert.IsTrue(await fixture.DownloadOriginalAsync(fixture.First, source, store));
        Assert.IsFalse(await fixture.DownloadOriginalAsync(fixture.First, source, store));

        var actual = fixture.Reader.MessageInformation(reader, scope, anchor).Media.Single();
        Assert.AreEqual(revision.Value, actual.Id);
        Assert.AreEqual(length, actual.Length);
        Assert.AreEqual(ReaderMediaAvailability.Unavailable, actual.State);
        Assert.AreEqual(ArchiveJobCondition.SourceSizeLimit, actual.Condition);
        Assert.IsFalse(actual.HasRetainedOriginal);
        Assert.IsNull(fixture.MapOriginals(store).Locate(owner, scope, revision, anchor));
        var replay = (ArchiveReplay.Available)fixture.Reader.ReplayAfter(reader, WorkspaceA, start);
        Assert.AreEqual(ArchiveResource.Archive, replay.Events.Single().Resource);

        using var output = new MemoryStream();
        fixture.ExportWriter(originals: store).Write(owner, scope, fixture.FirstChat, new(ChatExportFormat.HtmlZip, null, null, "UTC"),
            output, CancellationToken.None, fixture.Root);
        using var zip = new ZipArchive(output, ZipArchiveMode.Read);
        StringAssert.Contains(ReadZipText(zip, "page-0001.html"), "Exceeds the Telegram web-file size limit");
    }

    private sealed class FixtureOversizedWebFile : ITelegramOriginalSource
    {
        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            _ = TelegramOriginalLocation.WebFileOffset(offset, request.Length);
            throw new AssertFailedException("The synthetic web-file transfer should exceed the source size limit.");
        }
    }

    [TestMethod]
    public async Task OriginalVerificationDistinguishesUnavailableVolumeMissingAndDamagedBytes()
    {
        using var fixture = new ArchiveFixture();
        var (store, revision, bytes) = fixture.CaptureOfflineExportFixture(unknownDisplay: true);
        fixture.MaintainRetention();
        store.FixturePath = Path.Combine(fixture.Root, "synthetic-missing-photo.png");
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        var repairs = fixture.RepairOperations(store);
        Task<OriginalCheckResult> Verify() => repairs.CheckAsync(principal, scope, anchor, revision, CancellationToken.None);
        ReaderMedia ReadMedia() => fixture.Reader.MessageInformation(principal, scope, anchor).Media.Single();

        store.VolumeUnavailable = true;
        Assert.AreEqual(OriginalCheckState.VolumeUnavailable, (await Verify()).State);
        Assert.AreEqual(ReaderMediaAvailability.Available, ReadMedia().State);
        store.VolumeUnavailable = false;
        Assert.AreEqual(OriginalCheckState.MissingObject, (await Verify()).State);
        Assert.AreEqual(ReaderMediaAvailability.Repair, ReadMedia().State);
        Assert.AreEqual(ArchiveJobCondition.OriginalMissing, ReadMedia().Condition);
        await File.WriteAllBytesAsync(store.FixturePath, new byte[bytes.Length]);
        Assert.AreEqual(OriginalCheckState.IntegrityFailed, (await Verify()).State);
        Assert.AreEqual(ArchiveJobCondition.IntegrityRepair, ReadMedia().Condition);
        Assert.IsNull(ReadMedia().Width);
        await File.WriteAllBytesAsync(store.FixturePath, bytes);
        Assert.AreEqual(OriginalCheckState.Verified, (await Verify()).State);
        Assert.AreEqual(ReaderMediaAvailability.Available, ReadMedia().State);

        store.OpenFailure = new IOException("Synthetic temporary access failure.");
        Assert.AreEqual(OriginalCheckState.Unreadable, (await Verify()).State);
        Assert.AreEqual(ReaderMediaAvailability.Available, ReadMedia().State);
        store.OpenFailure = new DirectoryNotFoundException("Synthetic volume loss after the availability check.");
        Assert.AreEqual(OriginalCheckState.VolumeUnavailable, (await Verify()).State);
        Assert.AreEqual(ReaderMediaAvailability.Available, ReadMedia().State);
    }

    [TestMethod]
    public void StatisticsPreferencePersistsAndStorageDetailsStayOwnerOnlyOnACachedSample()
    {
        using var fixture = new ArchiveFixture();
        var original = fixture.CaptureOfflineExportFixture();
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        using var downloads = new DownloadService(fixture.Metadata, clock, new RecentMediaDownloads(clock));
        downloads.Refresh();
        var reader = new ReaderOperations(fixture.Metadata, original.Store, "1.0.0", fixture.Root, clock, downloadService: downloads);
        var scope = fixture.First.Scope;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var accountReader = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime),
            (_, _) => new WorkspaceAccess(WorkspaceRole.Reader, 1, [scope.AccountId]));
        var limited = accountReader.ResolvePrincipal(PrincipalFixture.Authorize(accountReader));
        Assert.IsFalse(reader.ReadStatisticsPreference(owner).HideMenu);
        reader.SetStatisticsPreference(owner, new(true));
        Assert.IsTrue(fixture.Reader.ReadStatisticsPreference(owner).HideMenu);
        Assert.IsFalse(reader.ReadStatisticsPreference(PrincipalFixture.Local(WorkspaceB)).HideMenu);
        Assert.IsTrue(reader.Statistics(owner, scope, null, false).CanViewStorage);
        Assert.IsFalse(reader.Statistics(limited, scope, null, false).CanViewStorage);
        Assert.IsNull(reader.Storage(owner, WorkspaceA).Folder);
        Assert.AreEqual(fixture.Root, reader.Storage(owner, WorkspaceA, details: true).Folder);
        Assert.AreEqual((long)original.Bytes.Length, reader.Storage(owner, WorkspaceA, details: true).VerifiedMediaBytes);
        Assert.IsNull(reader.Storage(limited, WorkspaceA, details: true).Folder);
        Assert.IsNull(reader.Storage(limited, WorkspaceA, details: true).VerifiedMediaBytes);
        Assert.IsNull(reader.Storage(limited, WorkspaceA, details: true).DetailsSampledAt);
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.ReadRuntime(limited, WorkspaceA));
        var dashboard = reader.Dashboard(owner, WorkspaceA);
        var account = dashboard.Accounts.Single();
        Assert.AreEqual(fixture.DashboardTime, account.LastStatisticsAt);
        Assert.AreEqual(ReaderProvenance.Live, account.LastCaptureKind);
        Assert.AreEqual(new DashboardMediaWork(0, 0, 1, 0, 0, Activity: new DashboardMediaActivity(DashboardMediaPhase.Idle),
            SampledAt: fixture.DashboardTime), account.Media);
        Assert.IsFalse(dashboard.TranscriptConnectorReady);
    }

    [TestMethod]
    public void DetailedWorkerStorageSamplesAreReusedAndExpireIndependentlyOfLiveMetrics()
    {
        using var fixture = new ArchiveFixture();
        var (store, recording, bytes) = fixture.CaptureOfflineExportFixture();
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var reader = fixture.ReaderWithStorage(store, clock);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var initial = reader.Storage(owner, WorkspaceA, details: true);
        Assert.AreEqual((long)bytes.Length, initial.VerifiedMediaBytes);
        Assert.AreEqual(clock.UtcNow, initial.DetailsSampledAt);
        Assert.AreEqual(0L, reader.Storage(PrincipalFixture.Local(WorkspaceB), WorkspaceB, details: true).VerifiedMediaBytes);

        fixture.MarkOriginalDamaged(recording);
        clock.UtcNow = fixture.DashboardTime.AddSeconds(20);
        var cached = reader.Storage(owner, WorkspaceA, details: true);
        Assert.AreEqual(clock.UtcNow, cached.SampledAt);
        Assert.AreEqual(initial.DetailsSampledAt, cached.DetailsSampledAt);
        Assert.AreEqual(initial.VerifiedMediaBytes, cached.VerifiedMediaBytes);

        clock.UtcNow = fixture.DashboardTime.AddSeconds(31);
        var refreshed = reader.Storage(owner, WorkspaceA, details: true);
        Assert.AreEqual(0L, refreshed.VerifiedMediaBytes);
        Assert.AreEqual(clock.UtcNow, refreshed.DetailsSampledAt);
    }

    [TestMethod]
    public void ConnectedAuthorAttributionRequiresExactSenderAndAnAccountGrant()
    {
        using var fixture = new ArchiveFixture();
        var author = fixture.AddConnectedAuthor();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var messagePeer = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures([
            new MessageObservation(messagePeer, 19, new SourceTransition(0, 3), [3],
                new PresentMessage("Exact sender", [], Sender: new TelegramPeer(TelegramPeerKind.User, 105), SenderDisplay: "Synthetic speaker")),
            new MessageObservation(messagePeer, 20, new SourceTransition(0, 4), [4],
                new PresentMessage("Different sender", [], Sender: new TelegramPeer(TelegramPeerKind.Group, 105), SenderDisplay: "Synthetic speaker")),
        ]);
        var known = new ReaderAnchor(fixture.FirstChat, 19);
        var other = new ReaderAnchor(fixture.FirstChat, 20);
        var expected = new ReaderAccount(author.AccountId, "Synthetic credited account");
        var timeline = fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest));
        Assert.AreEqual(expected, timeline.Rows.Single(row => row.Anchor == known).ConnectedAuthor);
        Assert.IsNull(timeline.Rows.Single(row => row.Anchor == other).ConnectedAuthor);
        Assert.AreEqual(expected, fixture.Reader.MessageInformation(owner, scope, known).ConnectedAuthor);
        fixture.RemoveSyntheticGrant(author);
        Assert.IsNull(fixture.Reader.MessageInformation(owner, scope, known).ConnectedAuthor);
        Assert.IsNull(fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor == known).ConnectedAuthor);
    }

    private sealed class FixtureOriginalStore(MediaObjectKey key, byte[] bytes) : IBinaryStore
    {
        public bool Missing { get; set; }
        public string? ManagedPath { get; set; }
        public string? FixturePath { get; set; }
        public bool VolumeUnavailable { get; set; }
        public IOException? OpenFailure { get; set; }
        public long AvailableBytes => VolumeUnavailable ? throw new DriveNotFoundException() : long.MaxValue;

        public IPublishedOriginal OpenPublishedOriginal(MediaObjectKey selected, long length)
        {
            if (OpenFailure is { } failure)
                throw failure;
            if (Missing || selected != key || length != bytes.Length)
                throw new FileNotFoundException("Synthetic original is missing.");
            var content = FixturePath is { } file ? File.ReadAllBytes(file) : bytes;
            if (content.LongLength != length)
                throw new InvalidDataException("Synthetic original length mismatch.");
            return ManagedPath is { } path ? new FixtureLocalOriginal(content, path) : new FixturePublishedOriginal(content);
        }

        public void Stage(MediaObjectKey key, MediaChunk chunk, ReadOnlySpan<byte> bytes) => throw new NotSupportedException();
        public void Publish(MediaManifest manifest) => throw new NotSupportedException();
        public void VerifyPublished(MediaManifest manifest) => throw new NotSupportedException();
        public void VerifyRecovery(MediaManifest manifest, MediaRecoveryPhase phase) => throw new NotSupportedException();
        public void MoveVerifiedStage(MediaObjectKey key, long length) => throw new NotSupportedException();
        public void DeleteErasedObject(MediaObjectKey key) => throw new NotSupportedException();
        public void VerifyTransferChunk(MediaObjectKey key, long length, MediaChunk? chunk, bool published) => throw new NotSupportedException();
        public Task CopyPublishedRangeAsync(MediaManifest manifest, long start, long length, Stream destination, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private class FixturePublishedOriginal(byte[] bytes) : IPublishedOriginal
        {
            public void ReadVerified(MediaChunk chunk, Span<byte> destination)
            {
                var source = bytes.AsSpan(checked((int)chunk.Offset), chunk.Length);
                if (!MediaChunk.FromBytes(chunk.Offset, source).Sha256.AsSpan().SequenceEqual(chunk.Sha256.AsSpan()))
                    throw new InvalidDataException("Synthetic original digest mismatch.");
                source.CopyTo(destination);
            }

            public void Dispose() { }
        }

        private sealed class FixtureLocalOriginal(byte[] bytes, string path) : FixturePublishedOriginal(bytes), ILocalPublishedOriginal
        {
            public string ManagedPath => path;
        }
    }

    [TestMethod]
    public void JsonExportKeepsItsGenerationSnapshotWhileCaptureAddsAndEditsMessages()
    {
        using var fixture = new ArchiveFixture();
        var sent = new DateTimeOffset(2024, 3, 10, 4, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var recording = fixture.CaptureTranscriptRevisions(sent);
        var writer = fixture.ExportWriter();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var day = new DateOnly(2024, 3, 9);
        var selected = new ChatExportSelection(ChatExportFormat.Json, day, day, "America/New_York");
        Assert.AreEqual(sent, writer.Options(principal, scope, fixture.FirstChat).FirstSentAt);
        using var output = new OnWriteStream(() => fixture.CaptureWhileExporting(sent));
        writer.Write(principal, scope, fixture.FirstChat, selected, output, CancellationToken.None);
        using var snapshot = JsonDocument.Parse(output.ToArray());
        var json = snapshot.RootElement;
        Assert.AreEqual(1, json.GetProperty("schema_version").GetInt32());
        var export = json.GetProperty("archive");
        Assert.AreEqual(1, export.GetProperty("message_count").GetInt32());
        Assert.AreEqual(fixture.DashboardTime, export.GetProperty("snapshot_at").GetDateTimeOffset());
        var message = json.GetProperty("messages")[0];
        Assert.AreEqual(18L, message.GetProperty("message").GetProperty("anchor").GetProperty("message").GetInt64());
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), message.GetProperty("message").GetProperty("created_at").GetInt64());
        var revision = message.GetProperty("revisions").EnumerateArray().Single();
        Assert.AreEqual("Synthetic recording", revision.GetProperty("observation").GetProperty("text").GetString());
        var media = revision.GetProperty("media")[0];
        Assert.AreEqual(recording.Value, media.GetProperty("recording").GetProperty("id").GetInt64());
        Assert.AreEqual("unavailable", media.GetProperty("recording").GetProperty("state").GetString());
        Assert.HasCount(3, media.GetProperty("transcripts").EnumerateArray().ToArray());
        Assert.AreEqual(0, message.GetProperty("reactions").GetArrayLength());
        Assert.IsFalse(json.GetRawText().Contains("protected_locator", StringComparison.Ordinal));
        Assert.IsFalse(json.GetRawText().Contains("Synthetic after cutoff", StringComparison.Ordinal));
        Assert.IsFalse(json.GetRawText().Contains("Synthetic edit after cutoff", StringComparison.Ordinal));
        using var after = new MemoryStream();
        writer.Write(principal, scope, fixture.FirstChat, selected, after, CancellationToken.None);
        using var later = JsonDocument.Parse(after.ToArray());
        Assert.AreEqual(2, later.RootElement.GetProperty("archive").GetProperty("message_count").GetInt32());
        StringAssert.Contains(later.RootElement.GetRawText(), "Synthetic edit after cutoff");
        Assert.AreEqual(1, later.RootElement.GetProperty("messages")[0].GetProperty("reactions").GetArrayLength());
        using var allOutput = new MemoryStream();
        writer.Write(principal, scope, fixture.FirstChat, selected with { From = null, Through = null }, allOutput, CancellationToken.None);
        using var all = JsonDocument.Parse(allOutput.ToArray());
        var deleted = all.RootElement.GetProperty("messages")[0];
        Assert.IsTrue(deleted.GetProperty("message").GetProperty("deleted").GetBoolean());
        Assert.AreEqual("pebble from A", deleted.GetProperty("revisions")[0].GetProperty("observation").GetProperty("text").GetString());
        Assert.IsTrue(deleted.GetProperty("revisions")[1].GetProperty("observation").GetProperty("deleted").GetBoolean());
        using var overLimit = new MemoryStream();
        Assert.ThrowsExactly<ChatExportLimitException>(() => fixture.ExportWriter(1).Write(principal, scope, fixture.FirstChat,
            selected, overLimit, CancellationToken.None));
        Assert.AreEqual(0L, overLimit.Length);
    }

    [TestMethod]
    public void ExportsKeepTheOriginalObservationAndIncludeOnlyRecoveryVisibleAtGenerationStart()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var placeholder = new CapturedMedia(CapturedMediaKind.Other, null, null, null, null);
        var content = new PresentMessage("Synthetic message", [placeholder], SentAt: 110);
        var original = new MessageObservation(peer, 19, new SourceTransition(0, 3), [2], content);
        fixture.CommitFixtures([original]);
        var recovery = fixture.DetailRecovery();
        var source = new FixtureDetailSource(peer, [original with
        {
            State = content with { Detail = new ArchivedMessageDetail.Contact("Recovered example", null, null, null) },
        }]);
        Assert.AreEqual(1, recovery.Queue(principal, scope, chat, new()).Requested);
        var writer = fixture.ExportWriter(originals: fixture.CreateBinaryStore());
        var selection = new ChatExportSelection(ChatExportFormat.Json, null, null, "UTC");
        using var whileRecovering = new OnWriteStream(() =>
            Assert.IsTrue(recovery.ReceiveAsync(AccessAdmission.ResolveRuntime(fixture.First), fixture.First, source).GetAwaiter().GetResult()));
        writer.Write(principal, scope, chat, selection, whileRecovering, CancellationToken.None);
        using var first = JsonDocument.Parse(whileRecovering.ToArray());
        var earlier = Revisions(first);
        Assert.AreEqual(JsonValueKind.Null, earlier.GetProperty("observation").GetProperty("detail").ValueKind);
        Assert.IsFalse(earlier.TryGetProperty("recovered_detail", out _));

        using var output = new MemoryStream();
        writer.Write(principal, scope, chat, selection, output, CancellationToken.None);
        using var next = JsonDocument.Parse(output.ToArray());
        var later = Revisions(next);
        Assert.AreEqual(JsonValueKind.Null, later.GetProperty("observation").GetProperty("detail").ValueKind);
        var supplement = later.GetProperty("recovered_detail");
        Assert.AreEqual("Recovered example", supplement.GetProperty("detail").GetProperty("first").GetString());
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), supplement.GetProperty("observed_at").GetInt64());

        using var offline = new MemoryStream();
        writer.Write(principal, scope, chat, selection with { Format = ChatExportFormat.HtmlZip }, offline, CancellationToken.None, fixture.Root);
        offline.Position = 0;
        using var zip = new ZipArchive(offline, ZipArchiveMode.Read);
        var page = ReadZipText(zip, "page-0001.html");
        StringAssert.Contains(page, "Details recovered");
        StringAssert.Contains(page, "Recovered example");

        static JsonElement Revisions(JsonDocument export) => export.RootElement.GetProperty("messages").EnumerateArray()
            .Single(item => item.GetProperty("message").GetProperty("anchor").GetProperty("message").GetInt32() == 19)
            .GetProperty("revisions").EnumerateArray().Single();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PreparedExportInterruptsActiveDeliveryAndDiscardsThePartialFile(bool workerStops)
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        string token = PrincipalFixture.Authorize(access);
        var grant = access.ResolvePrincipal(token);
        using var exports = new PreparedChatExports(fixture.ExportWriter(), fixture.Root);
        var receipt = exports.Stage(grant, scope, chat, new(ChatExportFormat.Json, null, null, "UTC"), CancellationToken.None);
        using var stream = new InterruptExportWrite(() =>
        {
            if (workerStops) exports.Dispose();
            else access.Revoke(token);
        });

        using (var taken = exports.Take(grant, scope, chat, receipt.Id))
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => taken.DeliverAsync(grant, stream, CancellationToken.None));

        Assert.AreEqual(0L, stream.Length);
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(fixture.Root, "viewer-exports")));
    }

    private sealed class InterruptExportWrite(Action interrupt) : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => canceled.TrySetResult());
            interrupt();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    [TestMethod]
    public async Task PreparedExportRechecksTheGrantAndCleansUnusedFilesOnRestart()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        var selection = new ChatExportSelection(ChatExportFormat.Json, null, null, "UTC");
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        string token = PrincipalFixture.Authorize(access);
        var grant = access.ResolvePrincipal(token);
        var foreign = PrincipalFixture.Local(WorkspaceB);
        var root = fixture.Root;
        var temporary = Path.Combine(root, "viewer-exports");
        ChatExportReceipt completed;
        using (var exports = new PreparedChatExports(fixture.ExportWriter(), root))
        {
            Assert.ThrowsExactly<KeyNotFoundException>(() => exports.Stage(foreign, scope, chat, selection, CancellationToken.None));
            Assert.ThrowsExactly<OperationCanceledException>(() => exports.Stage(grant, scope, chat, selection, new CancellationToken(true)));
            Assert.IsEmpty(Directory.GetFiles(temporary));
            var receipt = exports.Stage(grant, scope, chat, selection, CancellationToken.None);
            Assert.ThrowsExactly<KeyNotFoundException>(() => exports.Check(foreign, scope, chat, receipt.Id));
            exports.Check(grant, scope, chat, receipt.Id);
            using (var delivery = exports.Take(grant, scope, chat, receipt.Id))
            using (var output = new MemoryStream())
            {
                await delivery.DeliverAsync(grant, output, CancellationToken.None);
                Assert.AreEqual(receipt.Length, output.Length);
                Assert.ThrowsExactly<KeyNotFoundException>(() => exports.Check(grant, scope, chat, receipt.Id));
            }
            completed = exports.Stage(grant, scope, chat, selection, CancellationToken.None);
            access.Revoke(token);
            Assert.ThrowsExactly<BrowserAccessExpiredException>(() => exports.Check(grant, scope, chat, completed.Id));
        }
        Assert.IsEmpty(Directory.GetFiles(temporary));
        string abandoned = Path.Combine(temporary, Guid.NewGuid().ToString("N") + ".partial");
        File.WriteAllText(abandoned, "Interrupted synthetic output");
        using var reopened = new PreparedChatExports(fixture.ExportWriter(), root);
        Assert.IsFalse(File.Exists(abandoned));
        var fresh = access.ResolvePrincipal(PrincipalFixture.Authorize(access));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reopened.Check(fresh, scope, chat, completed.Id));
    }

    private sealed class OnWriteStream(Action beforeFirstWrite) : MemoryStream
    {
        private Action? _callback = beforeFirstWrite;
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Interlocked.Exchange(ref _callback, null)?.Invoke();
            base.Write(buffer);
        }
    }

    [TestMethod]
    public void TranscriptReadsAndSearchRespectRecordingRevisionsAndAccountGrants()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var foreign = PrincipalFixture.Local(WorkspaceB);
        var anchor = new ReaderAnchor(fixture.FirstChat, 18);
        var recording = fixture.CaptureTranscriptRevisions();
        var page = fixture.Reader.Transcript(principal, scope, anchor, recording, null);
        CollectionAssert.AreEqual(new[] { TranscriptState.Available, TranscriptState.Available, TranscriptState.Processing },
            page.Revisions.Select(item => item.Summary.State).ToArray());
        Assert.AreEqual("Acoustic packing list.", page.Revisions[0].Text);
        Assert.AreEqual("Early workshop audio.", page.Revisions[1].Text);
        Assert.AreEqual("Synthetic connector", page.Recording.Transcript!.Source);
        Assert.AreEqual("en", page.Revisions[0].Summary.Language);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), page.Revisions[0].Summary.ObservedAt);
        var hits = fixture.Reader.Search(principal, scope, new("acoustic", fixture.FirstChat));
        var hit = hits.Transcripts!.Single();
        Assert.AreEqual(anchor, hit.Anchor);
        Assert.AreEqual(recording.Value, hit.Recording);
        Assert.IsNull(hit.Topic);
        Assert.AreEqual(0, fixture.Reader.Search(principal, scope, new("workshop")).TranscriptCount);
        Assert.AreEqual(0, fixture.Reader.Search(foreign, fixture.Second.Scope, new("acoustic")).TranscriptCount);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Transcript(foreign, scope, anchor, recording, null));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Transcript(principal, scope, anchor with { Message = Message }, recording, null));
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        string bearer = PrincipalFixture.Authorize(access);
        var grant = access.ResolvePrincipal(bearer);
        access.Revoke(bearer);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.Transcript(grant, scope, anchor, recording, null));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.Search(grant, scope, new("acoustic")));
    }

    [TestMethod]
    public async Task LocalOriginalActionsUseOnlyTheOwnersSelectedManagedAttachment()
    {
        using var fixture = new ArchiveFixture();
        var sample = fixture.CaptureOfflineExportFixture();
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        string managed = Path.Combine(Path.GetTempPath(), "Synthetic archive", "media", "originals", "proof");
        sample.Store.ManagedPath = managed;
        var shell = new SyntheticDesktopShell();
        var actions = fixture.DesktopFiles(sample.Store, shell);
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime),
            (_, _) => new WorkspaceAccess(WorkspaceRole.Owner, 1, [scope.AccountId]));
        string bearer = PrincipalFixture.Authorize(access);
        var principal = access.ResolvePrincipal(bearer);
        Assert.IsTrue(actions.Available(principal, scope));
        var copied = await actions.RunAsync(principal, scope, anchor, sample.Recording, DesktopOriginalAction.CopyPath, CancellationToken.None);
        Assert.AreEqual(managed, copied.Path);
        Assert.AreEqual(0, shell.Calls.Count);
        await actions.RunAsync(principal, scope, anchor, sample.Recording, DesktopOriginalAction.Open, CancellationToken.None);
        await actions.RunAsync(principal, scope, anchor, sample.Recording, DesktopOriginalAction.Reveal, CancellationToken.None);
        CollectionAssert.AreEqual(new (string, ArchiveOpenFormat?)[] { (managed, ArchiveOpenFormat.Png), (managed, null) }, shell.Calls.ToArray());

        var readAccess = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime),
            (_, _) => new WorkspaceAccess(WorkspaceRole.Reader, 1, [scope.AccountId]));
        var reader = readAccess.ResolvePrincipal(PrincipalFixture.Authorize(readAccess));
        Assert.IsFalse(actions.Available(reader, scope));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => actions.RunAsync(reader, scope, anchor, sample.Recording,
            DesktopOriginalAction.Open, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => actions.RunAsync(principal, scope, anchor with { Message = 20 },
            sample.Recording, DesktopOriginalAction.Reveal, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => actions.RunAsync(principal, fixture.Second.Scope, anchor, sample.Recording,
            DesktopOriginalAction.Reveal, CancellationToken.None));
        sample.Store.Missing = true;
        await Assert.ThrowsExactlyAsync<OriginalIntegrityException>(() => actions.RunAsync(principal, scope, anchor, sample.Recording,
            DesktopOriginalAction.Reveal, CancellationToken.None));
        access.Revoke(bearer);
        await Assert.ThrowsExactlyAsync<BrowserAccessExpiredException>(() => actions.RunAsync(principal, scope, anchor, sample.Recording,
            DesktopOriginalAction.Open, CancellationToken.None));
        Assert.AreEqual(2, shell.Calls.Count);
    }

    private sealed class SyntheticDesktopShell : IArchiveDesktopShell
    {
        internal List<(string Path, ArchiveOpenFormat? Format)> Calls { get; } = [];

        public Task OpenAsync(string managedPath, ArchiveOpenFormat format, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Calls.Add((managedPath, format));
            return Task.CompletedTask;
        }

        public Task RevealAsync(string managedPath, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Calls.Add((managedPath, null));
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public void MessageInformationShowsTheLastRetainedContentAndRespectsReaderAccountGrants()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        fixture.CaptureMessageInformation();
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime),
            (_, _) => new WorkspaceAccess(WorkspaceRole.Reader, 1, [scope.AccountId]));
        string bearer = PrincipalFixture.Authorize(access);
        var reader = access.ResolvePrincipal(bearer);
        var anchor = new ReaderAnchor(fixture.FirstChat, 18);
        var info = fixture.Reader.MessageInformation(reader, scope, anchor);
        Assert.AreEqual("Synthetic speaker", info.Sender);
        Assert.AreEqual("9007199254740994", info.SourceSender);
        Assert.AreEqual(fixture.DashboardTime.AddSeconds(-50).ToUnixTimeSeconds(), info.SentAt);
        Assert.AreEqual(fixture.DashboardTime.AddSeconds(-15).ToUnixTimeSeconds(), info.EditedAt);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), info.DeletedAt);
        Assert.AreEqual(ReaderPinStatus.Earlier, info.Pin);
        Assert.AreEqual(new ReaderAnchor(fixture.FirstChat, Message), info.Reply!.Anchor);
        Assert.AreEqual(info.Reply.Anchor, info.Forward!.Anchor);
        Assert.AreNotEqual(info.Observation, info.ContentObservation);
        var media = info.Media.Single();
        Assert.AreEqual("clip.ogg", media.Name);
        Assert.AreEqual("audio/ogg", media.Mime);
        Assert.AreEqual(128L, media.Length);
        Assert.AreEqual(19.25, media.DurationSeconds);
        Assert.AreEqual("Synthetic captions", media.Transcript!.Source);
        Assert.AreEqual(ReaderMediaAvailability.Unavailable, media.State);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.MessageInformation(reader, new(WorkspaceA, scope.AccountId + 1), anchor));
        access.Revoke(bearer);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.MessageInformation(reader, scope, anchor));
    }

    [TestMethod]
    public void CapturedPeerInformationAndEarlierPhotosStayWithTheAuthorizedAccountAndSender()
    {
        using var fixture = new ArchiveFixture();
        var thumbnail = fixture.CapturePeerInformation();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var chat = fixture.Reader.PeerInformation(owner, scope, fixture.FirstChat, null, null);
        Assert.AreEqual("Print Studio", chat.Peer.Name);
        Assert.AreEqual("proofroom", chat.Peer.Username);
        Assert.AreEqual("Local synthetic workshop.", chat.Peer.Bio);
        Assert.AreEqual(ReaderPeerKind.Group, chat.Peer.Kind);
        Assert.AreEqual("99", chat.Peer.TelegramId);
        Assert.AreEqual(12, chat.Peer.Participants);
        Assert.AreEqual(new ReaderAnchor(fixture.FirstChat, Message), chat.Oldest);
        Assert.AreEqual(2L, chat.Counts!.Messages);
        Assert.IsTrue(chat.Peer.HasPhotos);
        Assert.IsNull(chat.Peer.Avatar);

        var sender = fixture.Reader.PeerInformation(owner, scope, fixture.FirstChat, 18, null);
        Assert.AreEqual("Captured editor", sender.Peer.Name);
        Assert.AreEqual("9007199254740994", sender.Peer.TelegramId);
        Assert.AreEqual("syntheticeditor", sender.Peer.Username);
        Assert.AreEqual(ReaderPeerKind.Person, sender.Peer.Kind);
        Assert.IsNull(sender.Counts);
        CollectionAssert.AreEqual(thumbnail, sender.Peer.Avatar);

        var photos = fixture.Reader.ProfilePhotos(owner, scope, fixture.FirstChat, null, null);
        Assert.AreEqual(2, photos.Total);
        Assert.IsTrue(photos.Photos.All(photo => !photo.Current));
        Assert.IsNull(photos.Photos[0].Thumbnail);
        CollectionAssert.AreEqual(thumbnail, photos.Photos[1].Thumbnail);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), photos.Photos[1].ObservedAt);
        Assert.AreEqual(1, fixture.Reader.ProfilePhotos(owner, scope, fixture.FirstChat, 18, null).Total);

        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual("Synthetic chat B", fixture.Reader.PeerInformation(foreign, fixture.Second.Scope, fixture.SecondChat, null, null).Peer.Name);
        Assert.AreEqual(0, fixture.Reader.ProfilePhotos(foreign, fixture.Second.Scope, fixture.SecondChat, null, null).Total);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ProfilePhotos(foreign, scope, fixture.FirstChat, null, null));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.PeerInformation(owner, scope, fixture.FirstChat, 9900, null));
    }

    [TestMethod]
    public void ProfilePhotoPagesKeepTheirOrderAndCountWhenAnOlderAvatarReturns()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        for (int photo = 1; photo <= 26; photo++)
            fixture.ObserveProfilePhoto(photo, second: photo);

        var first = fixture.Reader.ProfilePhotos(owner, scope, chat, null, null);
        Assert.AreEqual(26, first.Total);
        Assert.HasCount(24, first.Photos);
        Assert.IsTrue(first.Photos[0].Current);
        Assert.IsNotNull(first.Next);
        Assert.IsNotNull(first.Snapshot);

        fixture.ObserveProfilePhoto(27, second: 27);
        byte[] thumbnail = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 0xff, 0xd9];
        fixture.ObserveProfilePhoto(1, second: 28, thumbnail);

        var older = fixture.Reader.ProfilePhotos(owner, scope, chat, null, first.Next, first.Snapshot);
        Assert.AreEqual(first.Snapshot, older.Snapshot);
        Assert.AreEqual(26, older.Total);
        CollectionAssert.AreEqual(new[] { 2, 1 }.Select(second => fixture.DashboardTime.AddSeconds(second).ToUnixTimeSeconds()).ToArray(),
            older.Photos.Select(photo => photo.ObservedAt).ToArray());
        Assert.IsTrue(older.Photos.All(photo => !photo.Current && photo.Thumbnail is null));
        Assert.IsNull(older.Next);

        var reopened = fixture.Reader.ProfilePhotos(owner, scope, chat, null, null);
        Assert.AreEqual(27, reopened.Total);
        Assert.IsTrue(reopened.Photos[0].Current);
        CollectionAssert.AreEqual(thumbnail, reopened.Photos[0].Thumbnail);
        Assert.AreEqual(fixture.DashboardTime.AddSeconds(28).ToUnixTimeSeconds(), reopened.Photos[0].ObservedAt);

        fixture.CapturePeerInformation();
        Assert.AreEqual(1, fixture.Reader.ProfilePhotos(owner, scope, chat, 18, null).Total);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ProfilePhotos(owner, scope, chat, 18, first.Next, first.Snapshot));
    }

    [TestMethod]
    public void HistoryCaptureRetainsTheLatestProfilePhotoEvenWithoutNewMessages()
    {
        using var fixture = new ArchiveFixture();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        fixture.ObserveProfilePhoto(51, second: 10);
        byte[] thumbnail = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 0xff, 0xd9];

        fixture.ObserveProfilePhotoFromHistory(52, second: 20, thumbnail);

        var photos = fixture.Reader.ProfilePhotos(principal, scope, chat, null, null);
        Assert.AreEqual(2, photos.Total);
        Assert.IsTrue(photos.Photos[0].Current);
        Assert.AreEqual(fixture.DashboardTime.AddSeconds(20).ToUnixTimeSeconds(), photos.Photos[0].ObservedAt);
        CollectionAssert.AreEqual(thumbnail, photos.Photos[0].Thumbnail);
        Assert.IsFalse(photos.Photos[1].Current);
        Assert.IsNull(photos.Photos[1].Thumbnail);
        CollectionAssert.AreEqual(thumbnail, fixture.Reader.PeerInformation(principal, scope, chat, null, null).Peer.Avatar);
        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual(0, fixture.Reader.ProfilePhotos(foreign, fixture.Second.Scope, fixture.SecondChat, null, null).Total);
    }

    [TestMethod]
    public async Task ChatPhotoChangeKeepsItsOriginalInTheScopedTimelineAndGallery()
    {
        using var fixture = new ArchiveFixture();
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        var peer = new TL.PeerChat { chat_id = 99 };
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 0xff, 0xd9];
        var service = new TL.MessageService
        {
            id = 19, peer_id = peer, date = fixture.DashboardTime.UtcDateTime,
            action = new TL.MessageActionChatEditPhoto
            {
                photo = new TL.Photo { id = 97, access_hash = 1, dc_id = 2, file_reference = [3],
                    sizes = [new TL.PhotoSize { type = "x", w = 640, h = 360, size = jpeg.Length }] },
            },
        };
        fixture.CommitFixtures([mapper.MapMessage(service, new SourceTransition(0, 3), _ => null)]);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        var timeline = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest));
        var row = timeline.Rows.Single(item => item.Anchor.Message == 19);
        Assert.AreEqual(ArchivedServiceKind.PhotoChanged, ((ArchivedMessageDetail.Service)row.Detail!).Event);
        var attachment = row.Media.Single();
        Assert.AreEqual(ArchivedMediaKind.Photo, attachment.Kind);
        Assert.AreEqual(640, attachment.Width);
        Assert.AreEqual(360, attachment.Height);
        var store = fixture.CreateBinaryStore();
        var source = new FixtureChatPhoto(jpeg);
        Assert.IsFalse(await fixture.DownloadOriginalAsync(fixture.SetFixtureChatSelection(false), source, store));
        var selected = fixture.SetFixtureChatSelection(true);
        int transfers = 0;
        while (transfers < 6 && await fixture.DownloadOriginalAsync(selected, source, store))
            transfers++;

        var gallery = fixture.Reader.Media(owner, scope, chat, null, ReaderMediaCategory.Visual, null);
        var original = gallery.Items.Single(item => item.Anchor.Message == 19).Media;
        Assert.AreEqual(attachment.Id, original.Id);
        Assert.AreEqual(ReaderMediaAvailability.Available, original.State);
        Assert.IsNotNull(fixture.MapOriginals(store).Locate(owner, scope, new(original.Id)));
        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.IsEmpty(fixture.Reader.Media(foreign, fixture.Second.Scope, fixture.SecondChat, null, ReaderMediaCategory.Visual, null).Items);
    }

    private sealed class FixtureChatPhoto(byte[] jpeg) : ITelegramOriginalSource
    {
        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            Assert.AreEqual(0L, offset);
            Assert.AreEqual(CapturedMediaKind.Photo, request.Kind);
            var location = TelegramOriginalLocation.Read(request.ProtectedReference.ToArray());
            Assert.IsInstanceOfType<TL.InputPhotoFileLocation>(location.Location);
            Assert.AreEqual(97L, ((TL.InputPhotoFileLocation)location.Location).id);
            return Task.FromResult(new TelegramOriginalChunk(jpeg, true, request.ProtectedReference));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ForumTopicsScopeReadingSearchAndDatesWhileOldTopicsFallBackToTheWholeChat(bool captureBeforeDiscovery)
    {
        using var fixture = new ArchiveFixture();
        long chat = fixture.CaptureForum(captureBeforeDiscovery: captureBeforeDiscovery);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var list = fixture.Reader.Forum(owner, scope, chat);
        Assert.IsTrue(list.Forum);
        Assert.AreEqual("General", list.Topics[0].Title);
        Assert.AreEqual(1, list.Topics[0].Messages);
        var proofs = list.Topics[1];
        Assert.AreEqual(71, proofs.Id);
        Assert.IsTrue(proofs.Pinned);
        Assert.AreEqual("9223372036854775807", proofs.IconEmoji);
        Assert.AreEqual(2, proofs.Messages);
        Assert.IsTrue(list.Topics.Single(topic => topic.Id == 72).Closed);
        Assert.AreEqual("Topic 73", list.Topics.Single(topic => topic.Id == 73).Title);
        Assert.IsFalse(fixture.Reader.Forum(owner, scope, fixture.FirstChat).Forum);

        var timeline = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest, Topic: 71));
        Assert.AreEqual(71, timeline.Topic);
        var information = fixture.Reader.PeerInformation(owner, scope, chat, null, 71);
        Assert.AreEqual(71, information.Topic);
        Assert.AreEqual("Proofs", information.TopicTitle);
        Assert.AreEqual(2L, information.Counts!.Messages);
        CollectionAssert.AreEqual(new long[] { 19, 20 }, timeline.Rows.Select(item => item.Anchor.Message).ToArray());
        Assert.IsTrue(timeline.Rows[0].Deleted);
        Assert.AreEqual(19L, fixture.Reader.CalendarAnchor(owner, scope, chat, null, TimeZoneInfo.Utc, 71).Anchor!.Message);
        var calendar = fixture.Reader.Calendar(owner, scope, chat, new(2030, 3, 1), TimeZoneInfo.Utc, 71);
        CollectionAssert.AreEqual(new[] { 2 }, calendar.ActiveDays.ToArray());
        var fallback = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest, Topic: 901));
        Assert.IsNull(fallback.Topic);
        Assert.AreEqual(5, fallback.Rows.Count);

        var search = fixture.Reader.Search(owner, scope, new("proof", chat, Topic: 71));
        Assert.AreEqual(2, search.MessageCount);
        Assert.AreEqual(0, search.ChatCount);
        Assert.IsTrue(search.Messages.Any(hit => hit.Deleted && hit.Anchor.Message == 19));
        var acrossAccount = fixture.Reader.Search(owner, scope, new("proof"));
        var named = acrossAccount.Messages.Single(hit => hit.Anchor == new ReaderAnchor(chat, 19));
        Assert.IsTrue(named.Deleted);
        Assert.AreEqual(71, named.Topic);
        var generalHit = acrossAccount.Messages.Single(hit => hit.Anchor == new ReaderAnchor(chat, 18));
        Assert.AreEqual(1, generalHit.Topic);
        Assert.AreEqual(1, fixture.Reader.Search(owner, scope, new("proof", chat, Topic: 1)).MessageCount);
        var general = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest, Topic: 1));
        Assert.AreEqual(1, general.Topic);
        Assert.AreEqual(18L, general.Rows.Single().Anchor.Message);
        var generalCounts = fixture.Reader.PeerInformation(owner, scope, chat, null, 1).Counts!;
        Assert.AreEqual(1L, generalCounts.Messages);
        Assert.AreEqual(1L, generalCounts.Media);
        var capture = fixture.Metadata.ReadTelegramLivePlan(scope)!.Authority;
        var recording = new MediaRevisionId(general.Rows.Single().Media.Single().Id);
        var transcript = new TranscriptResult(TranscriptState.Available, "Synthetic connector", "Captured forum audio");
        Assert.IsNotNull(new RetainedTranscripts(fixture.Metadata).Admit(AccessAdmission.ResolveRuntime(capture),
            capture, recording, Guid.NewGuid(), null, transcript));
        Assert.AreEqual(1, fixture.Reader.Search(owner, scope, new("forum audio", chat, Topic: 1)).TranscriptCount);
        Assert.AreEqual(0, fixture.Reader.Search(owner, scope, new("forum audio", chat, Topic: 71)).TranscriptCount);
        var transcriptHit = fixture.Reader.Search(owner, scope, new("forum audio")).Transcripts!.Single();
        Assert.AreEqual(recording.Value, transcriptHit.Recording);
        Assert.AreEqual(1, transcriptHit.Topic);
        foreach (long? filter in new long?[] { null, chat })
        {
            var changes = fixture.Reader.Changes(owner, scope, new(filter));
            var removed = changes.Items.Single(item => item.Cursor.Kind == ReaderChangeKind.Deletion);
            var published = changes.Items.Single(item => item.Cursor.Kind == ReaderChangeKind.Transcript);
            Assert.AreEqual(71, removed.Topic);
            Assert.AreEqual(1, published.Topic);
        }
        CollectionAssert.AreEqual(new[] { 3 }, fixture.Reader.Calendar(owner, scope, chat, new(2030, 3, 1), TimeZoneInfo.Utc, 1).ActiveDays.ToArray());
        Assert.AreEqual(new ReaderTelegramLinkTarget(chat, 18, 1), fixture.Reader.ResolveMessageLink(owner, scope,
            new TelegramMessageLink.Channel(411, 18), chat, 1));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ResolveMessageLink(owner, scope,
            TelegramMessageLink.Parse("t.me/c/411/71/18")!));
        var link = new TelegramMessageLink.Channel(411, 19);
        Assert.AreEqual(new ReaderTelegramLinkTarget(chat, 19, 71), fixture.Reader.ResolveMessageLink(owner, scope, link, chat, 71));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ResolveMessageLink(owner, scope, link, chat, 72));
        var privateTopic = TelegramMessageLink.Parse("tg://privatepost?channel=411&thread=71&post=19");
        Assert.IsNotNull(privateTopic);
        Assert.AreEqual(new ReaderTelegramLinkTarget(chat, 19, 71), fixture.Reader.ResolveMessageLink(owner, scope, privateTopic));
        Assert.AreEqual(new ReaderTelegramLinkTarget(chat, 19, 71), fixture.Reader.ResolveMessageLink(owner, scope,
            TelegramMessageLink.Parse("https://t.me/c/411/71/19?single")!));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ResolveMessageLink(owner, scope,
            TelegramMessageLink.Parse("t.me/c/411/72/19")!));
        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Forum(foreign, scope, chat));
    }

    [TestMethod]
    public void CrossChatQuotesResolveOnlyInTheCapturingAccountAndRetainAnUnavailableExcerpt()
    {
        using var fixture = new ArchiveFixture();
        long forum = fixture.CaptureForum();
        fixture.CaptureExternalReplies();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var rows = fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows;
        var linked = rows.Single(row => row.Anchor.Message == 18);
        Assert.IsNotNull(linked.Reply);
        Assert.AreEqual(new ReaderAnchor(forum, 19), linked.Reply.Anchor);
        Assert.AreEqual(71, linked.Reply.Topic);
        Assert.IsTrue(linked.Reply.Deleted);
        Assert.AreEqual("Captured wording", linked.Reply.Excerpt);
        Assert.AreEqual(linked.Reply, fixture.Reader.MessageInformation(owner, scope, linked.Anchor).Reply);

        var unavailable = rows.Single(row => row.Anchor.Message == 19);
        Assert.IsNotNull(unavailable.Reply);
        Assert.IsNull(unavailable.ReplyTo);
        Assert.IsNull(unavailable.Reply.Anchor);
        Assert.IsNull(unavailable.Reply.Sender);
        Assert.IsNull(unavailable.Reply.Topic);
        Assert.AreEqual("Contains hidden text", unavailable.Reply.Excerpt);
        var info = fixture.Reader.MessageInformation(owner, scope, unavailable.Anchor);
        Assert.AreEqual(unavailable.Reply, info.Reply);
        Assert.IsNull(info.ReplyTo);

        var writer = fixture.ExportWriter(originals: fixture.CreateBinaryStore());
        using var json = new MemoryStream();
        writer.Write(owner, scope, fixture.FirstChat, new(ChatExportFormat.Json, null, null, "UTC"), json, CancellationToken.None, fixture.Root);
        json.Position = 0;
        using var parsed = JsonDocument.Parse(json);
        var exported = parsed.RootElement.GetProperty("messages").EnumerateArray()
            .SelectMany(message => message.GetProperty("revisions").EnumerateArray())
            .Select(revision => revision.GetProperty("observation")).Single(observation =>
                observation.GetProperty("reply_to").ValueKind == JsonValueKind.Number && observation.GetProperty("reply_to").GetInt64() == 19);
        Assert.AreEqual(411L, exported.GetProperty("reply_peer").GetInt64());
        Assert.AreEqual("Captured wording", exported.GetProperty("reply_quote").GetProperty("text").GetString());

        using var offline = new MemoryStream();
        writer.Write(owner, scope, fixture.FirstChat, new(ChatExportFormat.HtmlZip, null, null, "UTC"), offline, CancellationToken.None, fixture.Root);
        using var zip = new ZipArchive(offline, ZipArchiveMode.Read);
        string html = ReadZipText(zip, "page-0001.html");
        StringAssert.Contains(html, "Captured wording");
        StringAssert.Contains(html, "Reply target is outside this export");
        Assert.IsFalse(html.Contains("Go to replied message", StringComparison.Ordinal));
    }

    [TestMethod]
    public void RepliesAndForwardsResolveTheRetainedSourcesOwnForumTopic()
    {
        using var fixture = new ArchiveFixture();
        long forum = fixture.CaptureForum(captureBeforeDiscovery: true);
        fixture.CaptureForumRelationships();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;

        var reply = fixture.Reader.Timeline(owner, scope, forum, new(ReaderTimelinePage.Latest, Topic: 72))
            .Rows.Single(row => row.Anchor.Message == 23);
        Assert.IsNotNull(reply.Reply);
        Assert.AreEqual(new ReaderAnchor(forum, 19), reply.Reply.Anchor);
        Assert.AreEqual(71, reply.Reply.Topic);
        Assert.IsTrue(reply.Reply.Deleted);
        Assert.AreEqual(reply.Reply, fixture.Reader.MessageInformation(owner, scope, reply.Anchor).Reply);
        var original = fixture.Reader.Timeline(owner, scope, forum, new(ReaderTimelinePage.Around, reply.Reply.Anchor, Topic: reply.Reply.Topic));
        Assert.IsTrue(original.Rows.Single(row => row.Anchor == reply.Reply.Anchor).Deleted);
        var deleted = fixture.Reader.DeletedMessages(owner, scope, forum, null, null).Messages
            .Single(row => row.Anchor == reply.Reply.Anchor);
        Assert.AreEqual(reply.Reply.Topic, deleted.Topic);

        var forward = fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor.Message == 18);
        Assert.IsNotNull(forward.Forward);
        Assert.AreEqual(new ReaderAnchor(forum, 18), forward.Forward.Anchor);
        Assert.AreEqual(1, forward.Forward.Topic);
        Assert.AreEqual(forward.Forward, fixture.Reader.MessageInformation(owner, scope, forward.Anchor).Forward);
        Assert.AreEqual(18L, fixture.Reader.Timeline(owner, scope, forum,
            new(ReaderTimelinePage.Around, forward.Forward.Anchor, Topic: forward.Forward.Topic)).Rows.Single().Anchor.Message);

        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.MessageInformation(foreign, scope, reply.Anchor));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.MessageInformation(foreign, scope, forward.Anchor));
    }

    [TestMethod]
    public void SparseForumEditsPreserveCapturedTopicMembership()
    {
        using var fixture = new ArchiveFixture();
        long chat = fixture.CaptureForum();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        fixture.ObserveForumEditWithoutTopic();
        var topic = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest, Topic: 71));
        Assert.AreEqual("Updated proof", topic.Rows.Single(row => row.Anchor.Message == 20).Text);
        var edited = fixture.Reader.EditedMessages(owner, scope, chat, "updated", null).Messages.Single();
        Assert.AreEqual(new ReaderAnchor(chat, 20), edited.Anchor);
        Assert.AreEqual(71, edited.Topic);
        Assert.AreEqual(20L, fixture.Reader.Search(owner, scope, new("updated", chat, Topic: 71)).Messages.Single().Anchor.Message);
        Assert.IsEmpty(fixture.Reader.Search(owner, scope, new("updated", chat, Topic: 1)).Messages);
        fixture.Metadata.RebuildProjections(scope);
        Assert.AreEqual(20L, fixture.Reader.Search(owner, scope, new("updated", chat, Topic: 71)).Messages.Single().Anchor.Message);
    }

    [TestMethod]
    [DataRow(184L)]
    [DataRow(-185L)]
    public async Task ForumTopicIconsUseVerifiedOriginalsFromTheirArchiveAccount(long document)
    {
        using var fixture = new ArchiveFixture();
        long chat = fixture.CaptureForum();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var authority = fixture.CaptureForumIcon(document);
        string documentKey = document.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var before = fixture.Reader.Forum(owner, scope, chat);
        Assert.AreEqual(documentKey, before.Topics.Single(topic => topic.Id == 74).IconEmoji);
        Assert.IsTrue(before.Emoji is null or { Count: 0 });

        var source = new FixtureTelegramEmoji();
        var store = fixture.CreateBinaryStore();
        int steps = 0;
        while (steps < 10 && await fixture.DownloadOriginalAsync(authority, source, store))
            steps++;

        CollectionAssert.AreEqual(new[] { document }, source.Documents.ToArray());
        var icons = fixture.Reader.Forum(owner, scope, chat).Emoji!;
        var icon = icons[documentKey];
        Assert.AreEqual(ReaderCustomEmojiFormat.Image, icon.Format);
        Assert.IsFalse(icons.ContainsKey(long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.IsNotNull(fixture.MapOriginals(store).Locate(owner, scope, new(icon.Media)));
        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.IsNull(fixture.MapOriginals(store).Locate(foreign, fixture.Second.Scope, new(icon.Media)));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Forum(foreign, scope, chat));
    }

    [TestMethod]
    public void ForumHistoryAddsUnknownMetadataAndPreservesLiveTitlesAndPins()
    {
        using var fixture = new ArchiveFixture();
        long chat = fixture.CaptureForum(historyCatalog: true);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var list = fixture.Reader.Forum(owner, fixture.First.Scope, chat);

        var pinned = list.Topics.Single(topic => topic.Id == 71);
        Assert.AreEqual("Proofs", pinned.Title);
        Assert.IsTrue(pinned.Pinned);
        var recovered = list.Topics.Single(topic => topic.Id == 73);
        Assert.AreEqual("Retained notes", recovered.Title);
        Assert.IsTrue(recovered.Closed);
        Assert.AreEqual(1, recovered.Messages);
    }

    [TestMethod]
    public void PinnedMessagesKeepCurrentStateAndPageOlderScopedAnchors()
    {
        using var fixture = new ArchiveFixture();
        fixture.CapturePinnedMessages();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var current = fixture.Reader.Pins(owner, scope, fixture.FirstChat, true, null);
        Assert.AreEqual(3, current.Current);
        Assert.AreEqual(25, current.Total);
        CollectionAssert.AreEqual(new long[] { 999, 19, 18 }, current.Pins.Select(pin => pin.Anchor.Message).ToArray());
        Assert.IsFalse(current.Pins[0].Available);
        Assert.AreEqual(ArchivedMediaKind.Photo, current.Pins[2].MediaKind);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), current.Pins[2].ObservedAt);

        var first = fixture.Reader.Pins(owner, scope, fixture.FirstChat, false, null);
        Assert.AreEqual(20, first.Pins.Count);
        Assert.IsNotNull(first.Next);
        var older = fixture.Reader.Pins(owner, scope, fixture.FirstChat, false, first.Next);
        Assert.AreEqual(5, older.Pins.Count);
        Assert.IsNull(older.Next);
        var pins = first.Pins.Concat(older.Pins).ToArray();
        Assert.AreEqual(25, pins.Select(pin => pin.Anchor).Distinct().Count());
        var deleted = pins.Single(pin => pin.Anchor.Message == Message);
        Assert.IsTrue(deleted.Deleted);
        Assert.IsFalse(deleted.Active);
        Assert.IsTrue(deleted.Available);
        var before = pins.Single(pin => pin.Anchor.Message == 20);
        Assert.IsFalse(before.Active);
        Assert.AreEqual("Contains hidden text", before.Preview);
        Assert.AreEqual(20L, fixture.Reader.Timeline(owner, scope, before.Anchor.Chat,
            new(ReaderTimelinePage.Around, before.Anchor)).Rows.Single(row => row.Anchor == before.Anchor).Anchor.Message);
        var foreign = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual("Foreign pinned post", fixture.Reader.Pins(foreign, fixture.Second.Scope, fixture.SecondChat, true, null).Pins.Single().Preview);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Pins(foreign, scope, fixture.FirstChat, false, null));
    }

    [TestMethod]
    public void VerifiedWebmPreviewRequiresAnEbmlWebmDocumentType()
    {
        Assert.AreEqual(OriginalPreviewType.Webm,
            OriginalPreviewTypes.FromPrefix(new byte[] { 0x1a, 0x45, 0xdf, 0xa3, 0x87, 0x42, 0x82, 0x84, 0x77, 0x65, 0x62, 0x6d }));
        Assert.IsNull(OriginalPreviewTypes.FromPrefix(new byte[] { 0x1a, 0x45, 0xdf, 0xa3, 0x77, 0x65, 0x62, 0x6d }));
        Assert.AreEqual("video/webm", OriginalPreviewType.Webm.Mime());
    }

    [TestMethod]
    public void VerifiedAudioPreviewTypesUseStoredBytes()
    {
        Assert.AreEqual(OriginalPreviewType.Mp3, OriginalPreviewTypes.FromPrefix(new byte[] { 0xff, 0xfb, 0x90, 0x64 }));
        Assert.AreEqual(OriginalPreviewType.Mp3, OriginalPreviewTypes.FromPrefix(new byte[] { 73, 68, 51, 4, 0, 0, 0, 0, 0, 0 }));
        Assert.IsNull(OriginalPreviewTypes.FromPrefix("ID3<!doctype html>"u8));
        Assert.IsNull(OriginalPreviewTypes.FromPrefix(new byte[] { 0xff, 0xff, 0xff, 0xff }));
        Assert.AreEqual(OriginalPreviewType.M4a, OriginalPreviewTypes.FromPrefix("\0\0\0\u0018ftypM4A "u8));
        Assert.AreEqual("audio/mpeg", OriginalPreviewType.Mp3.Mime());
        Assert.AreEqual("audio/mp4", OriginalPreviewType.M4a.Mime());
    }

    [TestMethod]
    public void PersonalSettingsSaveAndResetWallpaperWithoutAffectingOtherReadersOrNotificationConsent()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var other = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual(ReaderWallpaper.Plain, fixture.Reader.ReadWallpaper(owner));
        Assert.IsFalse(fixture.Reader.ReadNotifications(owner).Enabled);
        byte[] image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a4QAAAABJRU5ErkJggg==");
        var custom = new ReaderWallpaper(ReaderWallpaperKind.Custom, "image/png", image);
        fixture.Reader.SetWallpaper(owner, custom);
        fixture.Reader.SetNotifications(owner, new(true));

        var loaded = fixture.Reader.ReadWallpaper(owner);
        Assert.AreEqual(ReaderWallpaperKind.Custom, loaded.Kind);
        Assert.AreEqual("image/png", loaded.Mime);
        CollectionAssert.AreEqual(image, loaded.Image);
        Assert.IsTrue(fixture.Reader.ReadNotifications(owner).Enabled);
        Assert.AreEqual(ReaderWallpaper.Plain, fixture.Reader.ReadWallpaper(other));
        Assert.IsFalse(fixture.Reader.ReadNotifications(other).Enabled);
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Reader.SetWallpaper(owner, custom with { Mime = "image/svg+xml" }));
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Reader.SetWallpaper(owner, custom with { Image = new byte[1024 * 1024 + 1] }));
        fixture.Reader.SetWallpaper(owner, ReaderWallpaper.Plain);
        Assert.AreEqual(ReaderWallpaper.Plain, fixture.Reader.ReadWallpaper(owner));
        Assert.IsTrue(fixture.Reader.ReadNotifications(owner).Enabled);

        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        var bearer = PrincipalFixture.Authorize(access);
        var principal = access.ResolvePrincipal(bearer);
        access.Revoke(bearer);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.ReadWallpaper(principal));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.SetNotifications(principal, new(false)));
    }

    [TestMethod]
    public void SharedMediaKeepsCategoryPagesAndDeletedAttachmentsWithinTheGrantedArchive()
    {
        using var fixture = new ArchiveFixture();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var recording = fixture.CaptureGallery();
        var page = fixture.Reader.Media(principal, scope, fixture.FirstChat, null);
        CollectionAssert.AreEqual(new[] { ReaderMediaCategory.Visual, ReaderMediaCategory.Audio }, page.Categories.ToArray());
        Assert.AreEqual(ReaderMediaCategory.Visual, page.Category);
        Assert.AreEqual(50, page.Items.Count);
        Assert.IsNotNull(page.Next);
        var earlier = fixture.Reader.Media(principal, scope, fixture.FirstChat, page.Next, ReaderMediaCategory.Visual);
        Assert.IsNull(earlier.Next);
        var visual = page.Items.Concat(earlier.Items).ToArray();
        Assert.AreEqual(52, visual.Length);
        Assert.AreEqual(visual.Length, visual.Select(item => item.Media.Id).Distinct().Count());
        CollectionAssert.AreEqual(visual.Select(item => item.Media.Id).OrderDescending().ToArray(),
            visual.Select(item => item.Media.Id).ToArray());
        var deleted = visual.Single(item => item.DeletedAt.HasValue);
        Assert.AreEqual(19L, deleted.Anchor.Message);
        Assert.AreEqual("Synthetic retained photo", deleted.Caption);
        Assert.AreEqual("Synthetic photographer", deleted.Sender);
        Assert.AreEqual(fixture.DashboardTime.ToUnixTimeSeconds(), deleted.DeletedAt);
        Assert.AreNotEqual(ReaderMediaAvailability.Available, deleted.Media.State);

        var audio = fixture.Reader.Media(principal, scope, fixture.FirstChat, null, ReaderMediaCategory.Audio, "packing list");
        Assert.AreEqual(recording.Value, audio.Items.Single().Media.Id);
        Assert.AreEqual(recording.Value,
            fixture.Reader.Media(principal, scope, fixture.FirstChat, null, ReaderMediaCategory.Audio, "DEMO.OGG").Items.Single().Media.Id);
        Assert.AreEqual(0, fixture.Reader.Media(principal, scope, fixture.FirstChat, null, ReaderMediaCategory.Audio, "workshop").Items.Count);
        var foreign = PrincipalFixture.Local(WorkspaceB);
        var outside = fixture.Reader.Media(foreign, fixture.Second.Scope, fixture.SecondChat, null);
        CollectionAssert.AreEqual(new[] { ReaderMediaCategory.Files }, outside.Categories.ToArray());
        Assert.AreEqual("other-account.txt", outside.Items.Single().Media.Name);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Media(foreign, scope, fixture.FirstChat, null));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.LocateOriginal(foreign, scope, new(deleted.Media.Id)));
    }

    [TestMethod]
    public void ChangeFeedPagesMixedCapturedHistoryAndTracksUnseenIndependentlyOfItsFilters()
    {
        using var fixture = new ArchiveFixture();
        long otherChat = fixture.CaptureChangeFeed();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var first = fixture.Reader.Changes(principal, scope, new());
        Assert.AreEqual(new ReaderChangeFilters(ReaderChangeKind.All, ReaderChangePeriod.Week), first.Filters);
        Assert.AreEqual(24, first.Items.Count);
        Assert.IsNotNull(first.Next);
        var earlier = fixture.Reader.Changes(principal, scope, new(Before: first.Next));
        Assert.IsNull(earlier.Next);
        Assert.IsNull(earlier.Unseen);
        var items = first.Items.Concat(earlier.Items).ToArray();
        Assert.AreEqual(29, items.Length);
        Assert.AreEqual(items.Length, items.Select(item => item.Cursor).Distinct().Count());
        CollectionAssert.AreEqual(items.OrderByDescending(item => item.Cursor.ObservedAt)
            .ThenByDescending(item => item.Cursor.Commit).Select(item => item.Cursor).ToArray(),
            items.Select(item => item.Cursor).ToArray());
        Assert.IsTrue(items.All(item => item.Anchor.Chat == fixture.FirstChat && item.Provenance == ReaderProvenance.Live));
        Assert.IsNotNull(items.Single(item => item.Cursor.Kind == ReaderChangeKind.Deletion).Preview);
        Assert.AreEqual("Synthetic connector", items.First(item => item.Cursor.Kind == ReaderChangeKind.Transcript).Source);
        Assert.AreEqual("Acoustic packing list.", items.First(item => item.Cursor.Kind == ReaderChangeKind.Transcript).Preview);
        Assert.AreEqual(18L, items.Single(item => item.Cursor.Kind == ReaderChangeKind.ReactionWithdrawal).Anchor.Message);
        Assert.AreEqual(30, first.Unseen);

        var preferred = new ReaderChangeFilters(ReaderChangeKind.Transcript, ReaderChangePeriod.Month);
        fixture.Reader.SaveChangeFilters(principal, scope, preferred);
        var filtered = fixture.Reader.Changes(principal, scope, new());
        Assert.AreEqual(preferred, filtered.Filters);
        Assert.AreEqual(2, filtered.Items.Count);
        Assert.AreEqual(30, filtered.Unseen);

        var chat = fixture.Reader.Changes(principal, scope, new(otherChat));
        Assert.AreEqual(new ReaderChangeFilters(ReaderChangeKind.All, ReaderChangePeriod.All), chat.Filters);
        Assert.IsNull(chat.Unseen);
        Assert.AreEqual("Old second chat edit", chat.Items.Single().Preview);
        Assert.AreEqual(otherChat, chat.Items.Single().Anchor.Chat);
        Assert.AreEqual(0, fixture.Reader.Changes(principal, scope, new(otherChat,
            new(ReaderChangeKind.All, ReaderChangePeriod.Week))).Items.Count);
        Assert.AreEqual(preferred, fixture.Reader.Changes(principal, scope, new()).Filters);

        fixture.CaptureAdditionalChange();
        fixture.Reader.MarkChangesSeen(principal, scope, first.ThroughCommit);
        var afterMark = fixture.Reader.Changes(principal, scope, new());
        Assert.AreEqual(1, afterMark.Unseen);
        fixture.Reader.MarkChangesSeen(principal, scope, afterMark.ThroughCommit);
        fixture.Reader.MarkChangesSeen(principal, scope, first.ThroughCommit);
        Assert.AreEqual(0, fixture.Reader.Changes(principal, scope, new()).Unseen);
    }

    [TestMethod]
    public void ChangeFeedKeepsOverlappingSourceMessagesPrivateAcrossAccountsAndRevokedGrants()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureChangeFeed();
        var scope = fixture.First.Scope;
        var foreign = PrincipalFixture.Local(WorkspaceB);
        var outside = fixture.Reader.Changes(foreign, fixture.Second.Scope, new(fixture.SecondChat));
        var item = outside.Items.Single();
        Assert.AreEqual(18L, item.Anchor.Message);
        Assert.AreEqual("Other account edit", item.Preview);
        Assert.AreEqual(ReaderChangeKind.Edit, item.Cursor.Kind);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Changes(foreign, scope, new()));
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        var bearer = PrincipalFixture.Authorize(access);
        var grant = access.ResolvePrincipal(bearer);
        Assert.IsTrue(fixture.Reader.Changes(grant, scope, new(Filters: new(ReaderChangeKind.Transcript, ReaderChangePeriod.All)))
            .Items.All(change => change.Recording.HasValue && change.Preview is not null));
        access.Revoke(bearer);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.Changes(grant, scope,
            new(Filters: new(ReaderChangeKind.Transcript, ReaderChangePeriod.All))));
    }

    [TestMethod]
    public void ReactionTimelineRetainsDropsAndReturnsAtObservationTimeWithinTheSelectedAccount()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureReactionChanges();
        var a = PrincipalFixture.Local(WorkspaceA);
        var b = PrincipalFixture.Local(WorkspaceB);
        var key = new ReaderAnchor(fixture.FirstChat, Message);
        var scope = fixture.First.Scope;
        var row = fixture.Reader.Timeline(a, scope, key.Chat, new(ReaderTimelinePage.Latest)).Rows.Single();
        Assert.AreEqual(1L, row.Revisions);
        Assert.AreEqual(2, row.Reactions!.Counts.Single().Count);
        Assert.IsTrue(row.Reactions.Earlier);

        var history = fixture.Reader.ReactionHistory(a, scope, key, null);
        CollectionAssert.AreEqual(new[] { 2, 0, 1, 4, 3 }, history.Observations.Select(item => item.Counts.Sum(count => count.Count)).ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(0, 5).Reverse().Select(i => fixture.DashboardTime.ToUnixTimeSeconds() + i).ToArray(),
            history.Observations.Select(item => item.ObservedAt).ToArray());
        Assert.IsFalse(history.Observations[^1].Earlier);
        Assert.IsNull(history.Next);
        var earlier = fixture.Reader.ReactionHistory(a, scope, key, history.Observations[2].Cursor);
        CollectionAssert.AreEqual(history.Observations.Skip(3).Select(item => item.Cursor).ToArray(),
            earlier.Observations.Select(item => item.Cursor).ToArray());
        Assert.IsNull(fixture.Reader.Timeline(b, fixture.Second.Scope, fixture.SecondChat, new(ReaderTimelinePage.Latest)).Rows.Single().Reactions);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ReactionHistory(b, scope, key, null));
        var access = new OwnerBrowserAccess(WorkspaceA, new ArchiveFixture.FixedClock(fixture.DashboardTime));
        string bearer = PrincipalFixture.Authorize(access);
        var grant = access.ResolvePrincipal(bearer);
        access.Revoke(bearer);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => fixture.Reader.ReactionHistory(grant, scope, key, null));
    }

    [TestMethod]
    public void RevisionHistoryDistinguishesMediaReplacementAndUnchangedAttachments()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureRevisionComparisons();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var history = fixture.Reader.History(principal, fixture.First.Scope, new(fixture.FirstChat, 18), null);
        var rows = history.Revisions;
        Assert.HasCount(4, rows);
        CollectionAssert.AreEqual(new[] { "First proof", "Later proof", "Later proof", "Later proof" },
            rows.Select(row => row.Text).ToArray());
        Assert.AreEqual(rows[0].MediaSignature, rows[1].MediaSignature);
        Assert.AreEqual(rows[1].MediaSignature, rows[2].MediaSignature);
        Assert.AreNotEqual(rows[2].MediaSignature, rows[3].MediaSignature);
        Assert.AreEqual(ArchivedTextKind.Bold, rows[2].Entities!.Single().Kind);
        Assert.AreEqual(ReaderMediaAvailability.Unavailable, rows[0].Media.Single().State);
        Assert.AreEqual(rows[^1].Id, history.CurrentObservation);
        Assert.IsTrue(history.FirstSeenEdited);
        Assert.IsNull(history.Next);
    }

    [TestMethod]
    public void CalendarFindsCapturedAndFollowingDaysWithinTheCurrentAccount()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureCalendarDays();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var other = PrincipalFixture.Local(WorkspaceB);
        var month = new DateOnly(2024, 3, 1);
        var utc = TimeZoneInfo.Utc;
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        CollectionAssert.AreEqual(new[] { 10, 12 }, fixture.Reader.Calendar(principal, scope, chat, month, utc).ActiveDays.ToArray());
        CollectionAssert.AreEqual(new[] { 9, 12 }, fixture.Reader.Calendar(principal, scope, chat, month, newYork).ActiveDays.ToArray());
        var reader = fixture.Reader;
        var onDay = reader.CalendarAnchor(principal, scope, chat, month.AddDays(8), newYork);
        Assert.AreEqual(18L, onDay.Anchor?.Message);
        Assert.IsFalse(onDay.FollowingDay);
        var emptyDay = reader.CalendarAnchor(principal, scope, chat, month.AddDays(9), newYork);
        Assert.AreEqual(19L, emptyDay.Anchor?.Message);
        Assert.IsTrue(emptyDay.FollowingDay);
        Assert.AreEqual(Message, reader.CalendarAnchor(principal, scope, chat, null, utc).Anchor?.Message);
        Assert.IsNull(reader.CalendarAnchor(principal, scope, chat, month.AddDays(12), utc).Anchor);
        Assert.HasCount(0, reader.Calendar(other, fixture.Second.Scope, fixture.SecondChat, month, utc).ActiveDays);
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Calendar(other, scope, chat, month, utc));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.CalendarAnchor(principal, scope, 999, month, utc));
    }

    [TestMethod]
    public void ArchiveSearchPagesPrefixesNewestFirstAndRejectsCursorsFromAnotherAccount()
    {
        using var fixture = new ArchiveFixture();
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures(Enumerable.Range(18, 23).Select(id =>
            (CaptureInput)new MessageObservation(peer, id, new SourceTransition(0, id - 15), [(byte)id],
                new PresentMessage("Synthetic pamphlet", [], SentAt: 1_700_000_000 - id))).ToArray());
        var scope = fixture.First.Scope;
        var principal = PrincipalFixture.Local(WorkspaceA);
        var query = new ReaderSearchQuery("pamph");
        var first = fixture.Reader.Search(principal, scope, query);
        Assert.AreEqual(23L, first.MessageCount);
        Assert.HasCount(20, first.Messages);
        Assert.IsNotNull(first.Next);
        var second = fixture.Reader.Search(principal, scope, query with { After = first.Next });
        Assert.HasCount(3, second.Messages);
        Assert.IsNull(second.Next);
        CollectionAssert.AreEqual(Enumerable.Range(18, 23).Select(id => (long)id).ToArray(),
            first.Messages.Concat(second.Messages).Select(row => row.Anchor.Message).ToArray());
        Assert.AreEqual(23L, fixture.Reader.Search(principal, scope, query with { Chat = fixture.FirstChat }).MessageCount);

        var other = PrincipalFixture.Local(WorkspaceB);
        var otherScope = fixture.Second.Scope;
        Assert.AreEqual(0L, fixture.Reader.Search(other, otherScope, query).MessageCount);
        long foreign = fixture.Reader.Search(other, otherScope, new("peb")).Messages.Single().Key;
        Assert.IsEmpty(fixture.Reader.Search(principal, scope, query with { After = foreign }).Messages);
    }

    [TestMethod]
    public void TagSearchKeepsLiteralTokensScopesAndCursorsSeparate()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureTags();
        var a = PrincipalFixture.Local(WorkspaceA);
        var b = PrincipalFixture.Local(WorkspaceB);
        var scope = fixture.First.Scope;
        var all = fixture.Reader.Search(a, scope, new("#Proof_Set", TagScope: ReaderTagScope.All));
        Assert.AreEqual(23L, all.MessageCount);
        Assert.AreEqual(0L, all.ChatCount);
        Assert.HasCount(20, all.Messages);
        Assert.IsNotNull(all.Next);
        var next = fixture.Reader.Search(a, scope, new("#Proof_Set", After: all.Next, TagScope: ReaderTagScope.All));
        Assert.HasCount(3, next.Messages);
        Assert.HasCount(23, all.Messages.Concat(next.Messages).Select(hit => hit.Key).Distinct().ToArray());
        Assert.AreEqual(22L, fixture.Reader.Search(a, scope, new("#proof_set", fixture.FirstChat, TagScope: ReaderTagScope.Chat)).MessageCount);
        Assert.AreEqual(1L, fixture.Reader.Search(a, scope, new("#proof_set", TagScope: ReaderTagScope.Mine)).MessageCount);
        Assert.AreEqual("Cost $USD", fixture.Reader.Search(a, scope, new("$USD", TagScope: ReaderTagScope.All)).Messages.Single().Text);
        Assert.AreEqual(0L, fixture.Reader.Search(b, fixture.Second.Scope, new("#proof_set", TagScope: ReaderTagScope.All)).MessageCount);
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Reader.Search(a, scope, new("#proof OR *", TagScope: ReaderTagScope.All)));
    }

    [TestMethod]
    public void ChatFoldersArchiveMembershipAndAliasesFollowTheAccount()
    {
        using var fixture = new ArchiveFixture();
        var a = PrincipalFixture.Local(WorkspaceA);
        var b = PrincipalFixture.Local(WorkspaceB);
        fixture.CaptureChatGroups();

        var summary = fixture.Reader.ChatGroups(a, fixture.First.Scope);
        Assert.AreEqual(1, summary.ArchivedCount);
        Assert.AreEqual(new ReaderFolder(8, "Proofs", "🖨", 1), summary.Folders.Single());
        Assert.AreEqual(0, fixture.Reader.Roster(a, fixture.First.Scope, null).Chats.Count);
        Assert.AreEqual(fixture.FirstChat, fixture.Reader.Roster(a, fixture.First.Scope, null, archived: true).Chats.Single().Chat);
        Assert.AreEqual(fixture.FirstChat, fixture.Reader.Roster(a, fixture.First.Scope, null, folder: 8).Chats.Single().Chat);
        Assert.AreEqual(0, fixture.Reader.ChatGroups(b, fixture.Second.Scope).Folders.Count);
        Assert.AreEqual(0, fixture.Reader.Roster(b, fixture.Second.Scope, null, archived: true).Chats.Count);
        Assert.AreEqual(1L, fixture.Reader.Search(a, fixture.First.Scope, new ReaderSearchQuery("@stud")).ChatCount);

        var link = TelegramMessageLink.Parse("https://t.me/Studio_Proofs/17")!;
        Assert.AreEqual(new ReaderTelegramLinkTarget(fixture.FirstChat, Message, null), fixture.Reader.ResolveMessageLink(a, fixture.First.Scope, link));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ResolveMessageLink(b, fixture.Second.Scope, link));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ResolveMessageLink(a, fixture.First.Scope,
            TelegramMessageLink.Parse("https://t.me/Studio_Proofs/999")!));
        Assert.IsNull(TelegramMessageLink.Parse("https://t.me.invalid/Studio_Proofs/17"));
        Assert.IsNull(TelegramMessageLink.Parse("https://t.me/Studio_Proofs/s/17"));
        Assert.IsNull(TelegramMessageLink.Parse("https://t.me/Studio_Proofs/71/17?thread=72"));
        Assert.IsNull(TelegramMessageLink.Parse("https://t.me/Studio_Proofs/17?%63omment=23"));
        Assert.AreEqual(new TelegramMessageLink.Public("studio_proofs", 17), TelegramMessageLink.Parse("telegram.dog/s/Studio_Proofs/17"));
        Assert.AreEqual(new TelegramMessageLink.Public("studio_proofs", 17), TelegramMessageLink.Parse("tg:resolve?domain=Studio_Proofs&post=17"));
        Assert.AreEqual(new TelegramMessageLink.Channel(900L, 17), TelegramMessageLink.Parse("t.me/c/900/17?single"));

        fixture.CaptureChatGroups(removeFolder: true);
        Assert.AreEqual(0, fixture.Reader.ChatGroups(a, fixture.First.Scope).Folders.Count);
        Assert.AreEqual(0, fixture.Reader.Roster(a, fixture.First.Scope, null, archived: true).Chats.Count);
        Assert.AreEqual(fixture.FirstChat, fixture.Reader.Roster(a, fixture.First.Scope, null).Chats.Single().Chat);
        Assert.AreEqual(new ReaderTelegramLinkTarget(fixture.FirstChat, Message, null), fixture.Reader.ResolveMessageLink(a, fixture.First.Scope, link));
    }

    [TestMethod]
    public void TelegramFolderRefreshChangesTheAccountRosterWithoutChangingSelection()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var other = PrincipalFixture.Local(WorkspaceB);
        var scope = fixture.First.Scope;
        fixture.CaptureChatGroups();
        var group = new TelegramPeer(TelegramPeerKind.Group, 99);
        var unknown = new TelegramPeer(TelegramPeerKind.User, 99);
        var policy = fixture.Metadata.ReadTelegramCatalog(scope, 0, "");
        DiscoveredTelegramFolder[] folders = [new(12, "Orders", "📦"), new(8, "Print proofs", "🖨")];
        var page = new TelegramFolderPage(folders, [new(group, [12]), new(unknown, [8])]);

        Assert.IsFalse(fixture.Metadata.TryPublishTelegramFolders(fixture.First with { Generation = fixture.First.Generation + 1 }, page));
        Assert.AreEqual("Proofs", fixture.Reader.ChatGroups(owner, scope).Folders.Single().Name);
        Assert.IsTrue(fixture.Metadata.TryPublishTelegramFolders(fixture.First, page));
        CollectionAssert.AreEqual(new[] { new ReaderFolder(12, "Orders", "📦", 1), new ReaderFolder(8, "Print proofs", "🖨", 0) },
            fixture.Reader.ChatGroups(owner, scope).Folders.ToArray());
        Assert.AreEqual(fixture.FirstChat, fixture.Reader.Roster(owner, scope, null, folder: 12).Chats.Single().Chat);
        Assert.IsEmpty(fixture.Reader.Roster(owner, scope, null, folder: 8).Chats);
        Assert.IsEmpty(fixture.Reader.ChatGroups(other, fixture.Second.Scope).Folders);
        var after = fixture.Metadata.ReadTelegramCatalog(scope, 0, "");
        Assert.AreEqual(policy.Revisions, after.Revisions);
        CollectionAssert.AreEqual(policy.Chats.ToArray(), after.Chats.ToArray());

        Assert.IsTrue(fixture.Metadata.TryPublishTelegramFolders(fixture.First, new([], [])));
        Assert.IsEmpty(fixture.Reader.ChatGroups(owner, scope).Folders);
        Assert.AreEqual(Message, fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows.Single().Anchor.Message);
    }

    [TestMethod]
    public void TelegramArchiveMovesUpdateOnlyTheOriginatingAccountRoster()
    {
        using var fixture = new ArchiveFixture();
        var scope = fixture.First.Scope;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var other = PrincipalFixture.Local(WorkspaceB);
        var original = fixture.Reader.Roster(owner, scope, null).Chats.Single();
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        CaptureInput[] Observe(int folder, int pts) => mapper.MapUpdate(new TL.UpdateFolderPeers
        {
            pts = pts, pts_count = 1,
            folder_peers = [new TL.FolderPeer { peer = new TL.PeerChat { chat_id = 99 }, folder_id = folder },
                new TL.FolderPeer { peer = new TL.PeerChat { chat_id = 999 }, folder_id = folder }],
        }, _ => null).ToArray();

        fixture.CommitFixtures(Observe(1, 3));
        Assert.AreEqual(1, fixture.Reader.ChatGroups(owner, scope).ArchivedCount);
        Assert.IsEmpty(fixture.Reader.Roster(owner, scope, null).Chats);
        Assert.AreEqual(original, fixture.Reader.Roster(owner, scope, null, archived: true).Chats.Single());
        Assert.AreEqual(0, fixture.Reader.ChatGroups(other, fixture.Second.Scope).ArchivedCount);
        var notifications = (ArchiveReplay.Available)fixture.Reader.ReplayAfter(owner, WorkspaceA, fixture.FirstCursor);
        Assert.IsTrue(notifications.Events.Any(item => item.Account == scope.AccountId && item.Resource == ArchiveResource.Archive));

        fixture.CommitFixtures(Observe(0, 4), previousReceipt: 2);
        Assert.AreEqual(0, fixture.Reader.ChatGroups(owner, scope).ArchivedCount);
        Assert.IsEmpty(fixture.Reader.Roster(owner, scope, null, archived: true).Chats);
        Assert.AreEqual(original, fixture.Reader.Roster(owner, scope, null).Chats.Single());
        var retained = fixture.Reader.Timeline(owner, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows.Single();
        Assert.AreEqual(Message, retained.Anchor.Message);
        Assert.AreEqual("pebble from A", retained.Text);
    }

    [TestMethod]
    public void ConversationKeepsTextEntitiesAndLinksToAGivenAccountsRetainedReply()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureRichReplies();
        var query = new ReaderTimelineQuery(ReaderTimelinePage.Latest);
        var principal = PrincipalFixture.Local(WorkspaceA);
        var rows = fixture.Reader.Timeline(principal, fixture.First.Scope, fixture.FirstChat, query).Rows;
        var retained = rows.Single(row => row.Anchor.Message == 19);
        Assert.AreEqual(new ArchivedTextEntity(ArchivedTextKind.Bold, 0, 5), retained.Entities!.Single());
        Assert.AreEqual(new ReaderReply(new(fixture.FirstChat, 18), "Synthetic sender", "Contains hidden text", true), retained.Reply);
        Assert.IsNull(rows.Single(row => row.Anchor.Message == 20).Reply);
        var original = fixture.Reader.History(principal, fixture.First.Scope, new(fixture.FirstChat, 18), null);
        Assert.AreEqual(new ArchivedTextEntity(ArchivedTextKind.Spoiler, 0, 8), original.Revisions[0].Entities!.Single());
        Assert.IsTrue(original.Revisions[1].Deleted);
        var deleted = fixture.Reader.DeletedMessages(principal, fixture.First.Scope, fixture.FirstChat, "retained", null);
        Assert.AreEqual(1, deleted.Count);
        Assert.AreEqual("Contains hidden text", deleted.Messages.Single().Text);
        Assert.AreEqual(0, fixture.Reader.DeletedMessages(principal, fixture.First.Scope, fixture.FirstChat, "unmatched", null).Count);
        var hit = fixture.Reader.Search(principal, fixture.First.Scope, new ReaderSearchQuery("retained")).Messages.Single();
        Assert.IsTrue(hit.Deleted);
        Assert.AreEqual("Contains hidden text", hit.Text);
        var changes = fixture.Reader.Changes(principal, fixture.First.Scope, new(fixture.FirstChat));
        Assert.AreEqual("Contains hidden text", changes.Items.Single(item => item.Cursor.Kind == ReaderChangeKind.Deletion).Preview);
        Assert.AreEqual("Contains hidden text", changes.Items.Single(item => item.Anchor.Message == 21).Preview);
    }

    [TestMethod]
    public void EditPreviewAndEditedQueryDistinguishEarlierVersionsAndFirstSeenEdited()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureRichReplies();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var edits = fixture.Reader.EditedMessages(principal, scope, fixture.FirstChat, null, null);
        Assert.AreEqual(2, edits.Count);
        CollectionAssert.AreEqual(new[] { 21L, 19L }, edits.Messages.Select(row => row.Anchor.Message).ToArray());
        var present = fixture.Reader.EditedMessages(principal, scope, fixture.FirstChat, "archive", null).Messages.Single();
        Assert.AreEqual(19L, present.Anchor.Message);
        Assert.AreEqual("Reply from A", fixture.Reader.PreviousEdit(principal, scope, present.Anchor, present.Observation)?.Text);
        var firstSeen = edits.Messages[0];
        Assert.AreEqual("Contains hidden text", firstSeen.Text);
        Assert.AreEqual("Contains hidden text", fixture.Reader.Roster(principal, scope, null).Chats.Single().Preview);
        Assert.IsNull(fixture.Reader.PreviousEdit(principal, scope, firstSeen.Anchor, firstSeen.Observation));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.PreviousEdit(principal, scope,
            new(fixture.FirstChat, Message), present.Observation));
        var revised = new MessageObservation(new TelegramPeer(TelegramPeerKind.Group, 99), 21, new SourceTransition(0, 9), [8],
            new PresentMessage("Updated safe caption", [], EditedAt: 1_700_000_012));
        fixture.CommitFixtures([revised], previousReceipt: 2);
        var latest = fixture.Reader.EditedMessages(principal, scope, fixture.FirstChat, "updated", null).Messages.Single();
        Assert.AreEqual("Contains hidden text", fixture.Reader.PreviousEdit(principal, scope, latest.Anchor, latest.Observation)?.Text);

        var reaction = new ReactionObservation(new TelegramPeer(TelegramPeerKind.Group, 99), (int)Message,
            new ArchiveReactionSet([new(ArchivedReactionKind.Emoji, "👍", 1)]));
        fixture.CommitFixtures([reaction], previousReceipt: 3);
        var message = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows
            .Single(row => row.Anchor.Message == Message);
        Assert.IsNull(message.EditedAt);
        Assert.IsNotNull(message.Reactions);
        Assert.HasCount(1, message.Reactions.Counts);
        var deleted = fixture.Reader.DeletedMessages(principal, scope, fixture.FirstChat, null, null);
        Assert.AreEqual(new ReaderHistoryCounts(edits.Count, deleted.Count), fixture.Reader.HistoryCounts(principal, scope, fixture.FirstChat));
        var other = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual(new ReaderHistoryCounts(0, 0), fixture.Reader.HistoryCounts(other, fixture.Second.Scope, fixture.SecondChat));
    }

    [TestMethod]
    public void SelectedRevisionOpensWithChronologicalContextAndScopedContinuations()
    {
        using var fixture = new ArchiveFixture();
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures(Enumerable.Range(1, 60).Select(index => (CaptureInput)new MessageObservation(peer, 18,
            new SourceTransition(0, index + 2), [(byte)(index + 25)],
            new PresentMessage($"Synthetic revision {index}", [], EditedAt: 1_700_000_000 + index))).ToArray());
        var reader = fixture.Reader;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 18);
        var oldest = reader.History(owner, scope, anchor, null);
        Assert.HasCount(32, oldest.Revisions);
        Assert.IsFalse(oldest.HasEarlier);
        var remaining = reader.History(owner, scope, anchor, oldest.Next);
        var all = oldest.Revisions.Concat(remaining.Revisions).ToArray();
        Assert.HasCount(60, all);
        var selected = all[36];

        var around = reader.History(owner, scope, anchor, null, selected.Id);
        Assert.IsTrue(around.HasEarlier);
        Assert.IsTrue(around.FirstSeenEdited);
        Assert.AreEqual(all[^1].Id, around.CurrentObservation);
        Assert.AreEqual(selected.Id, around.Revisions[16].Id);
        Assert.AreEqual(all[35].Id, around.Revisions[15].Id);
        var tail = reader.History(owner, scope, anchor, around.Next);
        Assert.IsNull(tail.Next);
        CollectionAssert.AreEqual(all.Skip(20).Select(row => row.Id).ToArray(),
            around.Revisions.Concat(tail.Revisions).Select(row => row.Id).ToArray());

        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.History(owner, scope, new(fixture.FirstChat, Message), null, selected.Id));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.History(PrincipalFixture.Local(WorkspaceB), fixture.Second.Scope,
            new(fixture.SecondChat, Message), null, selected.Id));
    }

    [TestMethod]
    public void TimelineWindowsKeepAlbumsTogetherAcrossBothPageEdges()
    {
        using var fixture = new ArchiveFixture();
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var photo = new CapturedMedia(CapturedMediaKind.Photo, 26, "image/jpeg", null, 1200,
            DisplayKind: ArchivedMediaKind.Photo, Width: 480, Height: 120);
        var captured = new List<CaptureInput>();
        foreach (int id in Enumerable.Range(18, 55))
        {
            long? album = id switch { >= 22 and <= 26 => 401, >= 68 => 402, _ => null };
            captured.Add(new MessageObservation(peer, id, new SourceTransition(0, id - 15), [1],
                new PresentMessage(id == 22 ? "Album cover" : "", album.HasValue ? [photo] : [], Album: album)));
        }
        captured.Add(new MessageObservation(peer, 24, new SourceTransition(0, 58), [2], new DeletedMessage()));
        fixture.CommitFixtures(captured);
        var reader = fixture.Reader;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;

        var latest = reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest));
        CollectionAssert.AreEqual(Enumerable.Range(22, 51).Select(id => (long)id).ToArray(), latest.Rows.Select(row => row.Anchor.Message).ToArray());
        Assert.IsTrue(latest.Older);
        Assert.IsFalse(latest.Newer);
        Assert.AreEqual("Album cover", latest.Rows[0].Text);
        Assert.AreEqual("401", latest.Rows[0].Album);
        Assert.IsTrue(latest.Rows[2].Deleted);
        Assert.AreEqual("401", latest.Rows[2].Album);
        Assert.AreEqual(ArchivedMediaKind.Photo, latest.Rows[2].DeletedMediaKind);

        var before = reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Before, latest.Rows[0].Anchor));
        Assert.AreEqual(21L, before.Rows[^1].Anchor.Message);
        Assert.IsFalse(before.Older);
        var after = reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.After, before.Rows[^1].Anchor));
        CollectionAssert.AreEqual(latest.Rows.Select(row => row.Anchor).ToArray(), after.Rows.Select(row => row.Anchor).ToArray());
        Assert.IsFalse(after.Newer);
        var around = reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Around, new ReaderAnchor(chat, 49)));
        CollectionAssert.AreEqual(latest.Rows.Select(row => row.Anchor).ToArray(), around.Rows.Select(row => row.Anchor).ToArray());
    }

    [TestMethod]
    public void ForwardOriginsAndAlbumMembersRemainScopedAndRetained()
    {
        using var fixture = new ArchiveFixture();
        fixture.CaptureAlbumForwards();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var rows = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest)).Rows;
        var live = rows.Single(row => row.Anchor.Message == 18);
        var deleted = rows.Single(row => row.Anchor.Message == 19);
        var hidden = rows.Single(row => row.Anchor.Message == 20);
        Assert.AreEqual(new ReaderForward("Synthetic chat A", new(fixture.FirstChat, Message)), live.Forward);
        Assert.AreEqual(new ReaderForward(null, null), hidden.Forward);
        Assert.AreEqual("9223372036854775807", live.Album);
        Assert.AreEqual(live.Album, deleted.Album);
        Assert.AreEqual(ArchivedMediaKind.Photo, deleted.DeletedMediaKind);
        var media = live.Media.Single();
        Assert.AreEqual(480, media.Width);
        Assert.AreEqual(120, media.Height);
        Assert.AreEqual(ReaderMediaAvailability.Unavailable, media.State);
        var retained = fixture.Reader.Retained(principal, scope, deleted.Anchor, null);
        Assert.AreEqual(ArchivedMediaKind.Photo, retained.Revisions.Single().Media.Single().Kind);
        var before = new ReaderAnchor(fixture.FirstChat, Message);
        var whileReading = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Around, before, before));
        Assert.AreEqual(2, whileReading.Arrivals);
        Assert.AreEqual(before, whileReading.Rows[0].Anchor);
    }

    [TestMethod]
    public void ForwardProvenanceHidesKnownOriginsOutsideTheReaderGrant()
    {
        using var fixture = new ArchiveFixture();
        long visibleChat = fixture.CaptureChangeFeed();
        var visible = new TelegramPeer(TelegramPeerKind.Channel, 411);
        var hidden = new TelegramPeer(TelegramPeerKind.Group, 99);
        var otherKind = new TelegramPeer(TelegramPeerKind.Channel, hidden.Id);
        var scope = fixture.First.Scope;
        var authority = fixture.Metadata.ReadTelegramLivePlan(scope)!.Authority;
        fixture.CommitFixtures([Forward(30, visible, 18), Forward(31, visible, 999), Forward(32, hidden, 18), Forward(33, otherKind, 18)],
            authority, previousReceipt: 5);

        var reader = fixture.CreateSelectedChatReader(visibleChat);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var ownerHidden = Read(owner, 32);
        Assert.IsNotNull(ownerHidden.SourceName);
        Assert.AreEqual(new ReaderAnchor(fixture.FirstChat, 18), ownerHidden.Anchor);
        Assert.AreEqual(new ReaderAnchor(visibleChat, 18), Read(reader, 30).Anchor);
        Assert.AreEqual("Synthetic second chat", Read(reader, 30).SourceName);
        Assert.AreEqual(new ReaderForward("Synthetic second chat", null), Read(reader, 31));
        Assert.AreEqual(new ReaderForward(null, null), Read(reader, 32));
        Assert.AreEqual(new ReaderForward(null, null), Read(reader, 33));
        fixture.RevokeSelectedChatReader();
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => Read(reader, 30));

        ReaderForward Read(Principal principal, int id) => fixture.Reader.Timeline(principal, scope, visibleChat, new(ReaderTimelinePage.Latest))
            .Rows.Single(row => row.Anchor.Message == id).Forward!;

        MessageObservation Forward(int id, TelegramPeer origin, int post) => new(visible, id, new(411, id), [(byte)id],
            new PresentMessage("Synthetic forwarded message", [], Forward: new(origin, post)));
    }

    [TestMethod]
    public void UnseenArrivalsAreBoundedAndStayScopedToTheReadingPosition()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        long chat = fixture.FirstChat;
        var seen = new ReaderAnchor(chat, Message);
        Assert.AreEqual(0, fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest, SeenThrough: seen)).Arrivals);

        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var arrivals = Enumerable.Range(18, 102).Select(id => (CaptureInput)new MessageObservation(peer, id,
            new(0, id), [(byte)id], new PresentMessage("Synthetic arrival", [])));
        fixture.CommitFixtures([.. arrivals, new MessageObservation(peer, 18, new(0, 120), [4], new DeletedMessage())]);
        var whileReading = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Around, seen, seen));
        Assert.AreEqual(100, whileReading.Arrivals);
        Assert.AreEqual(seen, whileReading.Rows[0].Anchor);
        var caughtUp = fixture.Reader.Timeline(owner, scope, chat, new(ReaderTimelinePage.Latest, SeenThrough: whileReading.Newest));
        Assert.AreEqual(0, caughtUp.Arrivals);
        Assert.AreEqual(whileReading.Newest, caughtUp.Rows[^1].Anchor);

        var otherChat = fixture.SecondChat;
        var otherOwner = PrincipalFixture.Local(WorkspaceB);
        var other = fixture.Reader.Timeline(otherOwner, fixture.Second.Scope, otherChat,
            new(ReaderTimelinePage.Latest, SeenThrough: new(otherChat, Message)));
        Assert.AreEqual(0, other.Arrivals);
        Assert.AreEqual(Message, other.Newest?.Message);
    }

    [TestMethod]
    public void ArchiveStatisticsInvalidateAfterCaptureAndStayInTheRequestedScope()
    {
        using var fixture = new ArchiveFixture();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var initial = fixture.Reader.Statistics(principal, scope, null, false);
        Assert.AreEqual(fixture.DashboardTime, initial.SampledAt);
        Assert.AreEqual(1L, initial.Counts.Chats);
        Assert.AreEqual(1L, initial.Counts.Messages);
        Assert.AreSame(initial, fixture.Reader.Statistics(principal, scope, null, false));
        fixture.CaptureAlbumForwards();
        var updated = fixture.Reader.Statistics(principal, scope, null, false);
        Assert.AreEqual(4L, updated.Counts.Messages);
        Assert.AreEqual(2L, updated.Counts.Media);
        Assert.AreEqual(0L, updated.Counts.OriginalBytes);
        Assert.AreEqual(updated.Counts, fixture.Reader.Statistics(principal, scope, fixture.FirstChat, true).Counts);
        var other = PrincipalFixture.Local(WorkspaceB);
        Assert.AreEqual(1L, fixture.Reader.Statistics(other, fixture.Second.Scope, null, false).Counts.Messages);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.Statistics(other, scope, null, false));
    }

    [TestMethod]
    public void StatisticsKeepScopedSamplesAcrossUnrelatedEventsAndRefreshAfterExpiryOrReplayGap()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var clock = new ArchiveFixture.FixedClock(fixture.DashboardTime);
        var reader = fixture.ReaderWithClock(clock);
        var account = reader.Statistics(owner, scope, null, false);
        var chat = reader.Statistics(owner, scope, fixture.FirstChat, false);

        var (other, otherChat) = fixture.Seed(WorkspaceA, 103, "Synthetic second account in workspace");
        Assert.AreEqual(fixture.FirstChat, otherChat);
        Assert.AreSame(account, reader.Statistics(owner, scope, null, false));
        Assert.AreSame(chat, reader.Statistics(owner, scope, fixture.FirstChat, false));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Statistics(owner, scope, long.MaxValue, false));
        Assert.AreEqual(1L, reader.Statistics(owner, other.Scope, otherChat, false).Counts.Messages);

        fixture.ScheduleFixtureReconciliation();
        Assert.AreSame(chat, reader.Statistics(owner, scope, fixture.FirstChat, false));

        clock.UtcNow = fixture.DashboardTime.AddMinutes(1);
        var manual = reader.Statistics(owner, scope, fixture.FirstChat, true);
        Assert.AreEqual(clock.UtcNow, manual.SampledAt);
        Assert.AreNotSame(chat, manual);
        clock.UtcNow = clock.UtcNow.AddMinutes(5).AddSeconds(1);
        var expired = reader.Statistics(owner, scope, fixture.FirstChat, false);
        Assert.AreEqual(clock.UtcNow, expired.SampledAt);
        Assert.AreNotSame(manual, expired);
        Assert.AreEqual(clock.UtcNow, reader.Dashboard(owner, WorkspaceA).Accounts.Single(item => item.Id == scope.AccountId).LastStatisticsAt);

        fixture.CaptureAlbumForwards();
        fixture.ExpireReplay(WorkspaceA);
        var recovered = reader.Statistics(owner, scope, fixture.FirstChat, false);
        Assert.AreEqual(4L, recovered.Counts.Messages);
        Assert.AreNotSame(expired, recovered);
        Assert.AreEqual(1L, reader.Statistics(owner, other.Scope, otherChat, false).Counts.Messages);
    }

    [TestMethod]
    public void PollTimelineKeepsObservedResultsWithoutAdmittingUnknownPeers()
    {
        using var fixture = new ArchiveFixture();
        fixture.CapturePollChanges();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 18);
        var current = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Around, anchor))
            .Rows.Single(row => row.Anchor == anchor);
        var latest = (ArchivedMessageDetail.Poll)current.Detail!;
        Assert.AreEqual("Which proof?", latest.Question);
        Assert.IsTrue(latest.Closed);
        Assert.AreEqual(3, latest.Results?.Total);
        var history = fixture.Reader.PollHistory(principal, scope, anchor, null);
        Assert.AreEqual(2, history.Observations.Count);
        Assert.AreEqual(current.DetailObservedAt, history.Observations[0].ObservedAt);
        Assert.AreEqual(1, ((ArchivedMessageDetail.Poll)history.Observations[^1].Detail).Results?.Total);
        var isolated = PrincipalFixture.Local(WorkspaceB);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.PollHistory(isolated, fixture.Second.Scope,
            new(fixture.SecondChat, 18), null));
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.PollHistory(isolated, scope, anchor, null));
    }

    [TestMethod]
    public void ArchivedCardsKeepPreviewVersionsAndMigrationLinksUseKnownSourcePeers()
    {
        using var fixture = new ArchiveFixture();
        var successor = fixture.CaptureCardChangesAndMigration();
        var principal = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        var timeline = fixture.Reader.Timeline(principal, scope, fixture.FirstChat, new(ReaderTimelinePage.Latest));
        Assert.AreEqual(successor, timeline.Migration!.Successor);
        Assert.AreEqual(ReaderMigrationState.Verified, timeline.Migration.State);
        Assert.IsTrue(timeline.Rows.Any(row => row.Anchor == new ReaderAnchor(successor, 17)));
        var oldest = new ReaderAnchor(fixture.FirstChat, Message);
        Assert.AreEqual(oldest, fixture.Reader.CalendarAnchor(principal, scope, successor, null, TimeZoneInfo.Utc).Anchor);
        var predecessorDetails = fixture.Reader.PeerInformation(principal, scope, fixture.FirstChat, null, null);
        var successorDetails = fixture.Reader.PeerInformation(principal, scope, successor, null, null);
        Assert.AreEqual(oldest, successorDetails.Oldest);
        Assert.AreEqual(5L, successorDetails.Counts!.Messages);
        Assert.AreEqual(predecessorDetails.Counts, successorDetails.Counts);
        var plainLink = TelegramMessageLink.Parse("https://t.me/c/411/17");
        Assert.IsNotNull(plainLink);
        Assert.AreEqual(new ReaderTelegramLinkTarget(successor, 17, null), fixture.Reader.ResolveMessageLink(principal, scope, plainLink));
        var wrongThread = TelegramMessageLink.Parse("https://t.me/c/411/71/17");
        Assert.IsNotNull(wrongThread);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.ResolveMessageLink(principal, scope, wrongThread));
        var preview = timeline.Rows.Single(row => row.Anchor == new ReaderAnchor(fixture.FirstChat, 18));
        Assert.IsTrue(preview.DetailChanged);
        Assert.AreEqual("Second proof", ((ArchivedMessageDetail.WebPreview)preview.Detail!).Title);
        var history = fixture.Reader.History(principal, scope, preview.Anchor, null);
        Assert.AreEqual("First proof", ((ArchivedMessageDetail.WebPreview)history.Revisions[0].Detail!).Title);
        var moved = timeline.Rows.Single(row => row.Anchor == new ReaderAnchor(fixture.FirstChat, 20));
        Assert.AreEqual("Synthetic actor", moved.Sender);
        Assert.AreEqual("411", ((ArchivedMessageDetail.Service)moved.Detail!).RelatedId);
        var unrelated = PrincipalFixture.Local(WorkspaceB);
        Assert.IsNull(fixture.Reader.Timeline(unrelated, fixture.Second.Scope, fixture.SecondChat, new(ReaderTimelinePage.Latest)).Migration);
    }

    [TestMethod]
    [DataRow("Capture.Receive")]
    [DataRow("Capture.ReceiveChannel")]
    [DataRow("Media.Download")]
    public async Task RuntimeCannotUseAnothersAuthorityOrAStaleFence(string operation)
    {
        using var fixture = new ArchiveFixture();
        var principal = AccessAdmission.ResolveRuntime(fixture.Second);
        var nonexistent = fixture.First with { Scope = new AccountArchive(MissingWorkspace, fixture.First.Scope.AccountId) };
        var stale = fixture.Second with { Generation = fixture.Second.Generation + 1 };
        var foreign = await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => fixture.RunSourceAsync(operation, principal, fixture.First));
        var missing = await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => fixture.RunSourceAsync(operation, principal, nonexistent));
        var outdated = await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => fixture.RunSourceAsync(operation, principal, stale));
        Assert.AreEqual(missing.Message, foreign.Message);
        Assert.AreEqual(missing.Message, outdated.Message);
    }

    [TestMethod]
    public void ResolveAndRevokeStayBoundToTheIssuingAccess()
    {
        var first = new OwnerBrowserAccess(WorkspaceA, TimeProvider.System);
        var second = new OwnerBrowserAccess(WorkspaceB, TimeProvider.System);
        const string missing = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string token = first.IssueGrant();
        var foreignResolve = Assert.ThrowsExactly<BrowserAccessExpiredException>(() => second.ResolvePrincipal(token));
        var missingResolve = Assert.ThrowsExactly<BrowserAccessExpiredException>(() => second.ResolvePrincipal(missing));
        Assert.AreEqual(missingResolve.Message, foreignResolve.Message);
        second.Revoke(token);
        second.Revoke(missing);
        var principal = first.ResolvePrincipal(token);
        Assert.AreEqual(WorkspaceA, principal.Workspace);

        using var delivery = principal.OpenStream();
        first.Revoke(token);
        Assert.IsTrue(delivery.Revoked.IsCancellationRequested);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => principal.Admit(() => true));
    }

    private sealed class ArchiveFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-operation-isolation-");
        private IArchiveMetadata _archive;
        private readonly WorkOperations _work;
        private readonly OriginalOperations _originals;
        private readonly TelegramOperations _telegram;
        private readonly CapturePolicyOperations _policy;
        private readonly TelegramLiveCapture _capture;
        private readonly ArchiveMediaDownloader _downloader;

        private readonly FixedClock _captureClock = new(DateTimeOffset.Parse("2030-03-04T05:06:07Z"));

        internal ArchiveFixture()
        {
            _archive = SqliteArchiveDatabase.Open(_root.FullName,
                new ArchiveIdentity("0123456789abcdef0123456789abcdef"), create: true, captureClock: _captureClock);
            using var connection = new SqliteConnection($"Data Source={Path.Combine(_root.FullName, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO Workspace (Id) VALUES (2);
                INSERT INTO BrowserStream (WorkspaceId, Epoch, HighWater, Floor)
                VALUES (2, '01112233-4455-6677-8899-AABBCCDDEEFF', 0, 0);
                INSERT INTO WorkspaceMembership (WorkspaceId, UserId, Active, Role, Revision) VALUES (2, 1, 1, 1, 0);
                """;
            seed.ExecuteNonQuery();

            (First, FirstChat) = Seed(WorkspaceA, 101, "A");
            (Second, SecondChat) = Seed(WorkspaceB, 102, "B");
            FirstCursor = _archive.ReadArchiveCursor(WorkspaceA);

            Reader = new ReaderOperations(_archive, null!, "1.0.0", _root.FullName, new FixedClock(DashboardTime));
            _work = new WorkOperations(_archive, null!);
            _originals = new OriginalOperations(_archive, null!);
            _telegram = new TelegramOperations(_archive, null!, new TelegramAccounts(_archive,
                (_, _) => throw new AssertFailedException("An out-of-scope command reached Telegram.")));
            _policy = new CapturePolicyOperations(_archive);
            _capture = new TelegramLiveCapture(_archive);
            _downloader = new ArchiveMediaDownloader(_archive, null!);
        }

        internal LiveCaptureAuthority First { get; }
        internal LiveCaptureAuthority Second { get; }
        internal long FirstChat { get; }
        internal long SecondChat { get; }
        internal ArchiveCursor FirstCursor { get; }
        internal ReaderOperations Reader { get; }
        internal WorkOperations Work => _work;
        internal IArchiveMetadata Metadata => _archive;
        internal IArchiveMetadata ReopenArchive() => ReopenArchive(out _);

        internal IArchiveMetadata ReopenArchive(out SqliteArchiveDatabase database)
        {
            var identity = _archive.Identity;
            _archive.Dispose();
            database = SqliteArchiveDatabase.Mount(_root.FullName, identity, create: false);
            return _archive = new TeleVault.Data.ArchiveOperations(database, identity, _captureClock);
        }
        internal string Root => _root.FullName;
        internal ArchiveWorkSnapshot ReadWork(Principal principal, long? account, bool includeFinished) =>
            _work.Snapshot(principal, WorkspaceA, account, 0, includeFinished);
        internal const string ExportPassword = "Synthetic export password.";

        internal void ConfigureExportAdministrator()
        {
            var owner = new OwnerBrowserAccess(WorkspaceA, _captureClock);
            ConfigureAdministrator(owner);
        }

        internal LocalAdministrator ConfigureAdministrator(OwnerBrowserAccess access)
        {
            var local = new LocalAdministrator(_archive, access, _captureClock);
            local.Configure(local.LaunchPath["/#setup=".Length..], ExportPassword);
            return local;
        }

        internal Task<string> RunNativeExport(NativeChatExport.ExportCommand command, IBinaryStore store, IArchiveFiles files,
            Func<string> readPassword, CancellationToken cancellation) =>
            NativeChatExport.ExportAsync(command, _archive, store, files,
                new(Path.Combine(Root, "secrets"), _archive.Identity, new FixtureViewerProtector(), files), readPassword, cancellation);

        internal ChatExportWriter ExportWriter(int limit = 100_000, IBinaryStore? originals = null,
            long zipLimit = 2L * 1024 * 1024 * 1024, int offlinePageSize = 100) =>
            new(_archive, limit, originals is null ? null : new OriginalOperations(_archive, originals), zipLimit, offlinePageSize);

        internal OriginalRepairOperations RepairOperations(IBinaryStore store) => new(_archive, store);

        internal void MarkOriginalDamaged(MediaRevisionId revision) => _archive.MarkOriginalDamaged(First.Scope, revision);

        internal MediaRevisionId CaptureUnfetchedAttachment(long length = 128)
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var media = new CapturedMedia(CapturedMediaKind.Photo, 98, "image/png", "synthetic.png", length,
                ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.Photo);
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null,
                [new MessageObservation(peer, 18, new(0, 3), [2], new PresentMessage("Synthetic attachment", [media]))])));
            return new(_archive.ReadReaderTimeline(First.Scope, FirstChat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == 18).Media.Single().Id);
        }

        internal void SetMediaJobAvailability(MediaRevisionId revision, ArchiveJobStatus status, ArchiveJobCondition? condition)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(Root, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE ArchiveJob SET Status = $status, Condition = $condition, Failures = 5
                WHERE WorkspaceId = $workspace AND AccountId = $account AND MediaId = $media
                """;
            command.Parameters.AddWithValue("$status", (int)status);
            command.Parameters.AddWithValue("$condition", condition is { } reason ? (object)(int)reason : DBNull.Value);
            command.Parameters.AddWithValue("$workspace", First.Scope.WorkspaceId);
            command.Parameters.AddWithValue("$account", First.Scope.AccountId);
            command.Parameters.AddWithValue("$media", revision.Value);
            Assert.AreEqual(1, command.ExecuteNonQuery());
        }

        internal void CommitFixtures(IReadOnlyList<CaptureInput> observations, LiveCaptureAuthority? authority = null, long previousReceipt = 1) =>
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority ?? First, previousReceipt, Guid.NewGuid(), null, [.. observations])));

        internal (long Allowed, long Hidden, long WithoutThumbnail) CaptureReaderThumbnails(byte[] jpeg)
        {
            var allowed = new TelegramPeer(TelegramPeerKind.Group, 99);
            var hidden = new TelegramPeer(TelegramPeerKind.Group, 99_002);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First,
                [new(allowed, "Synthetic granted chat"), new(hidden, "Synthetic private chat")]));
            var catalog = _archive.ReadTelegramCatalog(First.Scope, 0, string.Empty);
            long hiddenChat = catalog.Chats.Single(item => item.Id != FirstChat).Id;
            Assert.IsNotNull(_archive.TrySetTelegramSelection(First.Scope, catalog.Revisions.Desired, [new(hiddenChat, true)]));
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            var photo = new CapturedMedia(CapturedMediaKind.Photo, 98, "image/jpeg", "synthetic.jpg", 4096,
                Thumbnail: RetainedAttachmentThumbnail.Read(jpeg));
            CommitFixtures([
                new MessageObservation(allowed, 18, new(0, 3), [2], new PresentMessage("Granted JPEG", [photo, photo with
                    { SourceId = 99, Thumbnail = null }])),
                new MessageObservation(hidden, 18, new(0, 4), [3], new PresentMessage("Private JPEG", [photo])),
            ], authority);
            var latest = new ReaderTimelineQuery(ReaderTimelinePage.Latest);
            var granted = _archive.ReadReaderTimeline(First.Scope, FirstChat, latest).Rows.Single(row => row.Anchor.Message == 18);
            var excluded = _archive.ReadReaderTimeline(First.Scope, hiddenChat, latest).Rows.Single();
            return (granted.Media[0].Id, excluded.Media.Single().Id, granted.Media[1].Id);
        }

        internal LiveCaptureAuthority SetFixtureChatSelection(bool selected)
        {
            var policy = _archive.ReadTelegramCatalog(First.Scope, 0, string.Empty).Revisions;
            Assert.IsNotNull(_archive.TrySetTelegramSelection(First.Scope, policy.Desired, [new(FirstChat, selected)]));
            return _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
        }

        internal IBinaryStore CreateBinaryStore(FixtureArchiveFiles? files = null)
        {
            var identity = new ArchiveIdentity("0123456789abcdef0123456789abcdef");
            Directory.CreateDirectory(Path.Combine(Root, "database"));
            File.WriteAllText(Path.Combine(Root, "database", "store.id"), identity.Value);
            return LocalMediaStore.Open(Root, identity, create: true, files ?? new FixtureArchiveFiles());
        }

        internal Task<bool> DownloadOriginalAsync(LiveCaptureAuthority authority, ITelegramOriginalSource source, IBinaryStore store) =>
            new ArchiveMediaDownloader(_archive, store).DownloadAsync(AccessAdmission.ResolveRuntime(authority), authority, source);

        internal OriginalOperations MapOriginals(IBinaryStore store) => new(_archive, store);

        internal DetailRecoveryOperations DetailRecovery() => new(_archive, _captureClock);

        internal ReaderOperations ReaderWithStorage(IBinaryStore store, TimeProvider? clock = null) =>
            new(_archive, store, "1.0.0", Root, clock ?? _captureClock);

        internal ReaderOperations ReaderWithClock(TimeProvider clock, CaptureLiveness? liveness = null) =>
            new(_archive, null!, "1.0.0", Root, clock, liveness);

        internal void ScheduleFixtureReconciliation()
        {
            long before = _archive.ReadArchiveCursor(WorkspaceA).Sequence;
            _archive.ScheduleTelegramReconciliation(First);
            Assert.AreEqual(before + 1, _archive.ReadArchiveCursor(WorkspaceA).Sequence);
        }

        internal void MaintainRetention() => _archive.MaintainArchiveRetention(100, 1000);

        internal void ExpireReplay(long workspace)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(Root, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE BrowserNotification SET CommittedAt = 0 WHERE WorkspaceId = $workspace;";
            command.Parameters.AddWithValue("$workspace", workspace);
            Assert.IsGreaterThan(0, command.ExecuteNonQuery());
            _archive.MaintainBrowserReplay(workspace);
        }

        internal AccountArchive AddConnectedAuthor()
        {
            var snapshot = _archive.CreateTelegramAccount(WorkspaceA, "Synthetic credited account");
            Assert.IsNotNull(_archive.TrySaveTelegramAuthorization(snapshot, snapshot.Authorization with
            {
                Generation = 1, TelegramUser = 105, Registration = _archive.ReadTelegramRegistration(WorkspaceA),
                Phase = new TelegramAccountPhase.Connected(false),
            }));
            return snapshot.Scope;
        }

        internal void RemoveSyntheticGrant(AccountArchive scope, long user = 1)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(Root, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM TelegramAccountGrant WHERE WorkspaceId = $workspace AND AccountId = $account AND UserId = $user;";
            command.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
            command.Parameters.AddWithValue("$account", scope.AccountId);
            command.Parameters.AddWithValue("$user", user);
            Assert.AreEqual(1, command.ExecuteNonQuery());
        }

        internal (FixtureOriginalStore Store, MediaRevisionId Recording, byte[] Bytes) CaptureOfflineExportFixture(
            bool unknownDisplay = false, (byte[] Bytes, CapturedMedia Attachment)? sample = null, bool checkPublicationAfterCleanup = false)
        {
            CaptureTranscriptRevisions();
            var bytes = sample?.Bytes ?? Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aQ4cAAAAASUVORK5CYII=");
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var attachment = sample?.Attachment ?? new CapturedMedia(CapturedMediaKind.Photo, 98, "image/png", "../<img>.png",
                unknownDisplay ? null : bytes.Length, ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.Photo);
            var location = new ArchivedMessageDetail.Location(false, 48.5, 30.3, null, null, "Synthetic venue", null);
            var contact = new ArchivedMessageDetail.Contact("Synthetic", "Contact", "+000", null);
            var poll = new ArchivedMessageDetail.Poll("Synthetic question", false, false, [new("a", "Option")],
                new PollResultsSnapshot(2, [new("a", 2, null)]));
            var additions = new LiveCaptureBatch(First, 2, Guid.NewGuid(), null,
            [
                new MessageObservation(peer, 19, new SourceTransition(0, 4), [3],
                    new PresentMessage("<script> printed text", [attachment], ReplyTo: 18,
                        Entities: [new(ArchivedTextKind.Bold, 0, 8)], Detail: location)),
                new MessageObservation(peer, 20, new SourceTransition(0, 5), [4],
                    new PresentMessage("Synthetic contact", [], ReplyTo: 99, Detail: contact)),
                new MessageObservation(peer, 21, new SourceTransition(0, 6), [5], new PresentMessage("", [], Detail: poll, PollId: 707)),
                new ReactionObservation(peer, 19, new ArchiveReactionSet([new(ArchivedReactionKind.Emoji, "👍", 1)])),
            ]);
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(additions));
            var receipt = _archive.TryClaimMediaTransfer(First, long.MaxValue);
            Assert.IsNotNull(receipt);
            var key = receipt.Prefix.Key;
            var revision = receipt.Claim.Revision;
            int chunks = 0;
            for (int offset = 0; offset < bytes.Length;)
            {
                var chunk = MediaChunk.FromBytes(offset, bytes.AsSpan(offset, Math.Min(MediaChunk.MaximumLength, bytes.Length - offset)));
                offset += chunk.Length;
                chunks++;
                Assert.IsTrue(_archive.TryCommitMediaChunk(receipt, chunk, offset == bytes.Length, [7],
                    unknownDisplay ? null : OriginalPreviewTypes.FromPrefix(bytes)));
                if (offset < bytes.Length)
                {
                    receipt = _archive.TryClaimMediaTransfer(First, long.MaxValue);
                    Assert.IsNotNull(receipt);
                }
            }
            foreach (var phase in new[] { MediaRecoveryPhase.VerifyStage, MediaRecoveryPhase.Publish, MediaRecoveryPhase.VerifyPublished })
            {
                int attempts = phase == MediaRecoveryPhase.Publish ? 1 : chunks;
                for (int index = 0; index < attempts; index++)
                {
                    var attempt = _archive.TryClaimMediaTransfer(First, long.MaxValue);
                    Assert.IsNotNull(attempt);
                    Assert.AreEqual(phase, attempt.Phase);
                    Assert.IsTrue(_archive.TryCommitMediaVerification(attempt));
                    if (checkPublicationAfterCleanup && phase == MediaRecoveryPhase.VerifyPublished && index == attempts - 1)
                    {
                        MaintainRetention();
                        Assert.IsTrue(_archive.TryCommitMediaVerification(attempt));
                        Assert.IsFalse(_archive.TryCommitMediaVerification(attempt with
                        {
                            Claim = attempt.Claim with { AttemptId = attempt.Claim.AttemptId + 1 },
                        }));
                    }
                }
            }
            return (new(key, bytes), revision, bytes);
        }
        internal DateTimeOffset DashboardTime { get; } = DateTimeOffset.Parse("2030-03-04T05:06:07Z");
        internal void AdvanceCaptureClock(TimeSpan elapsed) => _captureClock.UtcNow += elapsed;
        internal Principal DashboardPrincipal { get; private set; } = null!;

        internal void PrepareDashboardAccounts()
        {
            var paused = _archive.CreateTelegramAccount(WorkspaceA, "Paused fixture");
            Assert.IsNotNull(_archive.TrySaveTelegramAuthorization(paused, paused.Authorization with
            {
                Generation = 1, TelegramUser = 104, Registration = _archive.ReadTelegramRegistration(WorkspaceA),
                WasPaused = true, Phase = new TelegramAccountPhase.Connected(true),
            }));
            var hidden = _archive.CreateTelegramAccount(WorkspaceA, "Hidden fixture");
            using var connection = new SqliteConnection($"Data Source={Path.Combine(_root.FullName, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM TelegramAccountGrant WHERE WorkspaceId = 1 AND AccountId = $account";
            command.Parameters.AddWithValue("$account", hidden.Scope.AccountId);
            Assert.AreEqual(1, command.ExecuteNonQuery());
            var access = new OwnerBrowserAccess(WorkspaceA, new FixedClock(DashboardTime), _archive.ReadWorkspaceAccess);
            DashboardPrincipal = access.ResolvePrincipal(access.IssueGrant());
        }

        internal (Principal Principal, long Account, long Chat, ArchiveCursor From) PrepareScopedReader()
        {
            var selected = AddConnectedAuthor();
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var plan = _archive.ReadTelegramLivePlan(selected)!.Authority;
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(plan, [new(peer, "Granted chat")]));
            var catalog = _archive.ReadTelegramCatalog(selected, 0, "");
            long chat = catalog.Chats.Single().Id;
            Assert.IsNotNull(_archive.TrySetTelegramSelection(selected, catalog.Revisions.Desired, [new(chat, true)]));
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [new(peer, "Hidden chat renamed")]));

            using var connection = new SqliteConnection($"Data Source={Path.Combine(Root, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ApplicationUser (Id) VALUES (2);
                INSERT INTO WorkspaceMembership (WorkspaceId, UserId, Active, Role, Revision) VALUES (1, 2, 1, 3, 0);
                INSERT INTO TelegramAccountGrant (WorkspaceId, AccountId, UserId) VALUES (1, $account, 2);
                """;
            command.Parameters.AddWithValue("$account", selected.AccountId);
            command.ExecuteNonQuery();
            var access = new OwnerBrowserAccess(WorkspaceA, new FixedClock(DashboardTime), _archive.ReadWorkspaceAccess);
            return (access.ResolvePrincipal(access.IssueGrant(2)), selected.AccountId, chat, FirstCursor);
        }

        internal Principal CreateSelectedChatReader(long chat)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(Root, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ApplicationUser (Id) VALUES (2);
                INSERT INTO WorkspaceMembership (WorkspaceId, UserId, Active, Role, Revision) VALUES (1, 2, 1, 3, 0);
                INSERT INTO TelegramChatGrant (WorkspaceId, AccountId, UserId, PeerId) VALUES (1, $account, 2, $chat);
                """;
            command.Parameters.AddWithValue("$account", First.Scope.AccountId);
            command.Parameters.AddWithValue("$chat", chat);
            command.ExecuteNonQuery();
            var access = new OwnerBrowserAccess(WorkspaceA, new FixedClock(DashboardTime), _archive.ReadWorkspaceAccess);
            return access.ResolvePrincipal(access.IssueGrant(2));
        }

        internal void RevokeSelectedChatReader()
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(Root, "archive.sqlite3")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                BEGIN;
                DELETE FROM TelegramChatGrant WHERE WorkspaceId = 1 AND UserId = 2;
                UPDATE WorkspaceMembership SET Revision = Revision + 1 WHERE WorkspaceId = 1 AND UserId = 2;
                COMMIT;
                """;
            command.ExecuteNonQuery();
        }

        internal void PreparePagedRoster()
        {
            var scope = First.Scope;
            var extra = Enumerable.Range(1, 51)
                .Select(index => new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.Group, 1000 + index), $"Extra {index}",
                    Username: index == 2 ? "synthetic_proofs" : null, Participants: index == 1 ? 12 : null))
                .ToArray();
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, extra));
            var catalog = _archive.ReadTelegramCatalog(scope, 0, "Extra");
            var updates = catalog.Chats.Select(chat => new TelegramSelectionEdit(chat.Id, true)).ToArray();
            Assert.IsNotNull(_archive.TrySetTelegramSelection(scope, catalog.Revisions.Desired, updates));
            var authority = _archive.ReadTelegramLivePlan(scope)!.Authority;
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var preview = new MessageObservation(peer, 18, new SourceTransition(0, 3), [2],
                new PresentMessage("newest retained preview", [], SentAt: 1_700_000_000, Outgoing: true));
            var removed = new MessageObservation(peer, 19, new SourceTransition(0, 4), [3],
                new PresentMessage("preview disappears", [], SentAt: 1_700_000_001));
            var deletion = new MessageObservation(peer, 19, new SourceTransition(0, 5), [4], new DeletedMessage());
            var audio = new CapturedMedia(CapturedMediaKind.Document, null, "audio/ogg", null, null,
                DisplayKind: ArchivedMediaKind.Voice);
            var voice = new MessageObservation(new(TelegramPeerKind.Group, 1004), 18, new SourceTransition(0, 6), [5],
                new PresentMessage("", [audio], SentAt: 1_699_999_999));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 1, Guid.NewGuid(), null, [preview, removed, deletion, voice])));
        }

        internal void CaptureChatGroups(bool removeFolder = false)
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var chat = new DiscoveredTelegramChat(peer, "Synthetic chat A", removeFolder ? "Current_Proofs" : "Studio_Proofs",
                Archived: !removeFolder, Folders: removeFolder ? [] : [8]);
            IReadOnlyList<DiscoveredTelegramFolder> folders = removeFolder ? [] : [new(8, "Proofs", "🖨")];
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [chat], folders));
        }

        internal MediaRevisionId CaptureTranscriptRevisions(long? sentAt = null)
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var audio = new CapturedMedia(CapturedMediaKind.Document, 87, "audio/ogg", "demo.ogg", 128, DisplayKind: ArchivedMediaKind.Voice);
            var message = new MessageObservation(peer, 18, new SourceTransition(0, 3), [2], new PresentMessage("Synthetic recording", [audio], SentAt: sentAt));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null, [message])));
            var scope = First.Scope;
            var recording = new MediaRevisionId(_archive.ReadReaderTimeline(scope, FirstChat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == 18).Media.Single().Id);
            var connector = new RetainedTranscripts(_archive);
            var runtime = AccessAdmission.ResolveRuntime(First);
            var processing = new TranscriptResult(TranscriptState.Processing, "Synthetic connector");
            var firstResult = new TranscriptResult(TranscriptState.Available, "Synthetic connector", "Early workshop audio.", "en");
            var secondResult = firstResult with { Text = "Acoustic packing list." };
            Guid firstDelivery = Guid.NewGuid();
            long? initial = connector.Admit(runtime, First, recording, firstDelivery, null, processing);
            Assert.IsNotNull(initial);
            Assert.AreEqual(initial, connector.Admit(runtime, First, recording, firstDelivery, null, processing));
            Assert.IsNull(connector.Admit(runtime, First, recording, firstDelivery, initial, firstResult));
            long? ready = connector.Admit(runtime, First, recording, Guid.NewGuid(), initial, firstResult);
            Assert.IsNotNull(ready);
            Assert.IsNull(connector.Admit(runtime, First, recording, Guid.NewGuid(), initial, secondResult));
            Assert.IsNotNull(connector.Admit(runtime, First, recording, Guid.NewGuid(), ready, secondResult));
            Assert.ThrowsExactly<KeyNotFoundException>(() => connector.Admit(runtime, Second, recording, Guid.NewGuid(), null, processing));
            Assert.IsNull(connector.Admit(AccessAdmission.ResolveRuntime(Second), Second, recording, Guid.NewGuid(), null, processing));
            return recording;
        }

        internal void CaptureWhileExporting(long sent)
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var edit = new MessageObservation(peer, 18, new SourceTransition(0, 4), [3],
                new PresentMessage("Synthetic edit after cutoff", [], SentAt: sent, EditedAt: sent + 10));
            var added = new MessageObservation(peer, 19, new SourceTransition(0, 5), [4],
                new PresentMessage("Synthetic after cutoff", [], SentAt: sent + 1));
            var deleted = new MessageObservation(peer, (int)Message, new SourceTransition(0, 6), [5], new DeletedMessage());
            var reaction = new ReactionObservation(peer, 18, new ArchiveReactionSet([new(ArchivedReactionKind.Emoji, "👍", 1)]));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 2, Guid.NewGuid(), null, [edit, added, deleted, reaction])));
        }

        internal MediaRevisionId CaptureGallery()
        {
            var recording = CaptureTranscriptRevisions(DashboardTime.ToUnixTimeSeconds());
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var photo = new CapturedMedia(CapturedMediaKind.Photo, 90, "image/jpeg", "proof.jpg", 128,
                Width: 640, Height: 480, DisplayKind: ArchivedMediaKind.Photo);
            var photos = Enumerable.Range(0, 52).Select(index => (CaptureInput)new MessageObservation(peer, 19 + index,
                new SourceTransition(0, 4 + index), [(byte)(50 + index)], new PresentMessage(
                    index == 0 ? "Synthetic retained photo" : "Recent photo", [photo with { SourceId = 90 + index }],
                    SenderDisplay: "Synthetic photographer", SentAt: DashboardTime.ToUnixTimeSeconds() - 60)));
            var deletion = new MessageObservation(peer, 19, new SourceTransition(0, 56), [111], new DeletedMessage());
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 2, Guid.NewGuid(), null, [.. photos, deletion])));

            var file = new CapturedMedia(CapturedMediaKind.Document, 90, "text/plain", "other-account.txt", 12);
            var other = new MessageObservation(peer, 19, new SourceTransition(0, 3), [50], new PresentMessage("", [file]));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(Second, 1, Guid.NewGuid(), null, [other])));
            return recording;
        }

        internal void CapturePinnedMessages()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var photo = new CapturedMedia(CapturedMediaKind.Photo, 55, "image/jpeg", null, 128);
            var first = new MessageObservation(peer, 18, new SourceTransition(0, 3), [41],
                new PresentMessage("", [photo], Pinned: true));
            var second = new MessageObservation(peer, 19, new SourceTransition(0, 4), [42], new PresentMessage("Latest pinned text", []));
            var archived = Enumerable.Range(20, 21).Select(id => (CaptureInput)new MessageObservation(peer, id,
                new SourceTransition(0, id - 15), [(byte)(id + 30)],
                new PresentMessage("Archive note", [], Entities: id == 20 ? [new(ArchivedTextKind.Spoiler, 0, 7)] : [], Pinned: true)));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null, [first, second, .. archived])));
            _captureClock.UtcNow = DashboardTime.AddSeconds(60);
            var unpins = Enumerable.Range(20, 21).Select(id => (CaptureInput)new PinObservation(peer, id, false, 48));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 2, Guid.NewGuid(), null,
                [new PinObservation(peer, (int)Message, true, 45), new PinObservation(peer, 18, true, 46),
                 new PinObservation(peer, 19, true, 47), .. unpins, new PinObservation(peer, 999, true, 49)])));
            _captureClock.UtcNow = DashboardTime.AddSeconds(120);
            var removed = new MessageObservation(peer, (int)Message, new SourceTransition(0, 50), [92], new DeletedMessage());
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 3, Guid.NewGuid(), null,
                [new PinObservation(peer, 20, true, 47), removed])));

            var other = new MessageObservation(peer, 19, new SourceTransition(0, 3), [42],
                new PresentMessage("Foreign pinned post", [], Pinned: true));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(Second, 1, Guid.NewGuid(), null, [other])));
        }

        internal long CaptureForum(bool historyCatalog = false, bool captureBeforeDiscovery = false)
        {
            var channel = new TelegramPeer(TelegramPeerKind.Channel, 411);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [new(channel, "Synthetic forum", Forum: captureBeforeDiscovery ? null : true)]));
            var catalog = _archive.ReadTelegramCatalog(First.Scope, 0, "forum");
            long chat = catalog.Chats.Single().Id;
            TelegramSelectionEdit[] selection = historyCatalog ? [new(FirstChat, false), new(chat, true)] : [new(chat, true)];
            Assert.IsNotNull(_archive.TrySetTelegramSelection(First.Scope, catalog.Revisions.Desired, selection));
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            long march2 = DashboardTime.AddDays(-2).ToUnixTimeSeconds();
            long march3 = DashboardTime.AddDays(-1).ToUnixTimeSeconds();
            var voice = new CapturedMedia(CapturedMediaKind.Document, 87, "audio/ogg", "general.ogg", 128,
                DisplayKind: ArchivedMediaKind.Voice);
            var photo = new CapturedMedia(CapturedMediaKind.Photo, 90, "image/jpeg", "proof.jpg", 128,
                DisplayKind: ArchivedMediaKind.Photo);
            MessageObservation Post(int id, int? topic, long date) =>
                new(channel, id, new(411, id), [(byte)id], new PresentMessage($"Proof {id}", id switch
                {
                    18 => [voice],
                    19 => [photo],
                    _ => [],
                }, SentAt: date, Topic: topic));
            long receipt = _archive.ReadLiveResume(First.Scope).Receipt;
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, receipt, Guid.NewGuid(), null,
                [Post(18, null, march3), new ForumTopicObservation(channel, new(71, "Proofs", 0xAABBCC, long.MaxValue)),
                 new ForumTopicObservation(channel, new(72, "Orders", Closed: true)),
                 new ForumPinOrder(channel, [71]), Post(19, 71, march2), Post(20, 71, march2),
                 Post(21, 72, march3), Post(22, 73, march3)])));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, receipt + 1, Guid.NewGuid(), null,
                [new MessageObservation(channel, 19, new(411, 23), [90], new DeletedMessage())])));
            if (historyCatalog)
            {
                var history = _archive.TryClaimTelegramHistory(authority);
                Assert.IsNotNull(history);
                Assert.AreEqual(channel, history.Request.Peer);
                Assert.IsTrue(_archive.TryCommitTelegramHistory(history, new(history.Request, 0, 0, [], Topics:
                    [new(71, "Stale title", Pinned: false), new(73, "Retained notes", Closed: true)])));
            }
            return chat;
        }

        internal void CaptureForumPins()
        {
            var channel = new TelegramPeer(TelegramPeerKind.Channel, 411);
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            long receipt = _archive.ReadLiveResume(First.Scope).Receipt;
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, receipt, Guid.NewGuid(), null,
                [new PinObservation(channel, 18, true, 24), new PinObservation(channel, 19, true, 25),
                 new PinObservation(channel, 20, true, 26), new PinObservation(channel, 21, true, 27),
                 new PinObservation(channel, 999, true, 28)])));
        }

        internal void ObserveForumEditWithoutTopic()
        {
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            var channel = new TelegramPeer(TelegramPeerKind.Channel, 411);
            long sent = DashboardTime.AddDays(-2).ToUnixTimeSeconds();
            var edit = new MessageObservation(channel, 20, new(411, 24), [91],
                new PresentMessage("Updated proof", [], SentAt: sent, EditedAt: sent + 1));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 3, Guid.NewGuid(), null, [edit])));
        }

        internal void CaptureForumRelationships()
        {
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            var forum = new TelegramPeer(TelegramPeerKind.Channel, 411);
            var chat = new TelegramPeer(TelegramPeerKind.Group, 99);
            var reply = new MessageObservation(forum, 23, new(411, 24), [92],
                new PresentMessage("Reply in a different topic", [], ReplyTo: 19, Topic: 72));
            var forward = new MessageObservation(chat, 18, new(0, 3), [93],
                new PresentMessage("Forward from General", [], Forward: new(forum, 18)));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 3, Guid.NewGuid(), null, [reply, forward])));
        }

        internal void CaptureExternalReplies()
        {
            var otherChat = new TelegramPeer(TelegramPeerKind.Channel, 999);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(Second, [new(otherChat, "Other archive channel")]));
            var other = _archive.ReadTelegramCatalog(Second.Scope, 0, "Other archive channel");
            Assert.IsNotNull(_archive.TrySetTelegramSelection(Second.Scope, other.Revisions.Desired, [new(other.Chats.Single().Id, true)]));
            var otherAuthority = _archive.ReadTelegramLivePlan(Second.Scope)!.Authority;
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(otherAuthority, 1, Guid.NewGuid(), null,
                [new MessageObservation(otherChat, 17, new(999, 17), [94], new PresentMessage("Evidence in a different archive", []))])));

            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
            CaptureInput Reply(int id, long channel, int target, string excerpt, TL.MessageEntity[]? entities = null) => mapper.MapMessage(new TL.Message
            {
                id = id, peer_id = new TL.PeerChat { chat_id = 99 }, date = DashboardTime.UtcDateTime, message = "Synthetic response",
                reply_to = new TL.MessageReplyHeader
                {
                    reply_to_msg_id = target, reply_to_peer_id = new TL.PeerChannel { channel_id = channel },
                    quote_text = excerpt, quote_entities = entities,
                },
            }, new(0, id), _ => null);
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 3, Guid.NewGuid(), null,
                [Reply(18, 411, 19, "Captured wording"), Reply(19, 999, 17, "Visible concealed",
                    [new TL.MessageEntitySpoiler { offset = 8, length = 9 }])])));
        }

        internal LiveCaptureAuthority CaptureForumIcon(long document)
        {
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            var channel = new TelegramPeer(TelegramPeerKind.Channel, 411);
            var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
            var created = new TL.MessageService
            {
                peer_id = new TL.PeerChannel { channel_id = channel.Id }, id = 74,
                date = DashboardTime.UtcDateTime,
                action = new TL.MessageActionTopicCreate { title = "Proof queue", icon_color = 0xAABBCC, icon_emoji_id = document },
            };
            var observation = mapper.MapMessage(created, new(411, 24), _ => null);
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 3, Guid.NewGuid(), null, [observation])));
            return authority;
        }

        internal byte[] CapturePeerInformation()
        {
            var group = new TelegramPeer(TelegramPeerKind.Group, 99);
            var actor = new TelegramPeer(TelegramPeerKind.User, 9_007_199_254_740_994);
            byte[] jpeg = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 0xff, 0xd9];
            var room = new DiscoveredTelegramChat(group, "Print Studio", "ProofRoom", Participants: 9, Photo: new(51, jpeg));
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First,
                [room, new(actor, "Synthetic editor", "SyntheticEditor", Photo: new(75, jpeg))]));
            _captureClock.UtcNow = DashboardTime.AddSeconds(15);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [room]));
            _captureClock.UtcNow = DashboardTime.AddSeconds(30);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [room with { Photo = new(52, null) }]));
            _captureClock.UtcNow = DashboardTime.AddSeconds(60);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [room with { Photo = new(0, null) }]));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null,
                [new PeerProfileObservation(group, new("Local synthetic workshop.", 12)),
                 new MessageObservation(group, 18, new(0, 3), [8], new PresentMessage("Synthetic edits", [],
                     Sender: actor, SenderDisplay: "Captured editor")),
                 new MessageObservation(group, 18, new(0, 4), [9], new DeletedMessage())])));
            return jpeg;
        }

        internal void ObserveProfilePhoto(long photo, int second, byte[]? thumbnail = null)
        {
            _captureClock.UtcNow = DashboardTime.AddSeconds(second);
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [new(peer, "Synthetic photo history", Photo: new(photo, thumbnail))]));
        }

        internal void ObserveProfilePhotoFromHistory(long photo, int second, byte[]? thumbnail)
        {
            _captureClock.UtcNow = DashboardTime.AddSeconds(second);
            var claim = _archive.TryClaimTelegramHistory(First);
            Assert.IsNotNull(claim);
            Assert.AreEqual(new TelegramHistoryRequest(new(TelegramPeerKind.Group, 99), 0, 0), claim.Request);
            Assert.IsTrue(_archive.TryCommitTelegramHistory(claim, new(claim.Request, 0, 0, [], Avatar: new(photo, thumbnail))));
        }

        internal void CaptureMessageInformation()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var actor = new TelegramPeer(TelegramPeerKind.User, 9_007_199_254_740_994);
            var audio = new CapturedMedia(CapturedMediaKind.Document, 100, "audio/ogg", "clip.ogg", 128,
                DisplayKind: ArchivedMediaKind.Voice, DurationSeconds: 19.25);
            var original = new PresentMessage("Original narration", [audio], DashboardTime.AddSeconds(-50).ToUnixTimeSeconds(),
                ReplyTo: (int)Message, Sender: actor, SenderDisplay: "Synthetic speaker", Forward: new(peer, (int)Message), Pinned: true);
            var edited = original with { Body = "Edited narration", EditedAt = DashboardTime.AddSeconds(-15).ToUnixTimeSeconds() };
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null,
                [new MessageObservation(peer, 18, new(0, 3), [8], original), new MessageObservation(peer, 18, new(0, 4), [9], edited)])));
            var saved = _archive.ReadReaderTimeline(First.Scope, FirstChat, new(ReaderTimelinePage.Latest)).Rows.Single(item => item.Anchor.Message == 18);
            var transcripts = new RetainedTranscripts(_archive);
            Assert.IsNotNull(transcripts.Admit(AccessAdmission.ResolveRuntime(First), First, new(saved.Media.Single().Id), Guid.NewGuid(), null,
                new(TranscriptState.Available, "Synthetic captions", "Workshop narration.", "en")));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 2, Guid.NewGuid(), null,
                [new MessageObservation(peer, 18, new(0, 5), [10], new DeletedMessage())])));
        }

        internal void LocateOriginal(Principal principal, AccountArchive scope, MediaRevisionId revision) =>
            _originals.Locate(principal, scope, revision);

        internal DesktopOriginals DesktopFiles(IBinaryStore store, IArchiveDesktopShell shell) =>
            new(new OriginalOperations(_archive, store), shell);

        internal long CaptureChangeFeed()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var other = new TelegramPeer(TelegramPeerKind.Channel, 411);
            long time = DashboardTime.ToUnixTimeSeconds();
            CaptureTranscriptRevisions(time - 60);
            CaptureWhileExporting(time - 60);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [new(other, "Synthetic second chat")]));
            var catalog = _archive.ReadTelegramCatalog(First.Scope, 0, "second");
            long otherChat = catalog.Chats.Single().Id;
            Assert.IsNotNull(_archive.TrySetTelegramSelection(First.Scope, catalog.Revisions.Desired, [new(otherChat, true)]));
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;

            _captureClock.UtcNow = DashboardTime.AddDays(-10);
            var old = new MessageObservation(other, 18, new SourceTransition(411, 4), [18],
                new PresentMessage("Old second chat edit", [], EditedAt: _captureClock.UtcNow.ToUnixTimeSeconds()));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 3, Guid.NewGuid(), null, [old])));

            _captureClock.UtcNow = DashboardTime;
            var changes = Enumerable.Range(0, 24).Select(index => (CaptureInput)new MessageObservation(peer, 18,
                new SourceTransition(0, 7 + index), [(byte)(21 + index)],
                new PresentMessage($"Captured edit {index + 1}", [], EditedAt: time - 30 + index)));
            var withdrawal = new ReactionObservation(peer, 18, new ArchiveReactionSet([]));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 4, Guid.NewGuid(), null, [.. changes, withdrawal])));

            var foreignPeer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var foreignEdit = new MessageObservation(foreignPeer, 18, new SourceTransition(0, 3), [91],
                new PresentMessage("Other account edit", [], EditedAt: time - 20));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(Second, 1, Guid.NewGuid(), null, [foreignEdit])));
            return otherChat;
        }

        internal void CaptureAdditionalChange()
        {
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            var edit = new MessageObservation(new(TelegramPeerKind.Group, 99), 18, new SourceTransition(0, 31), [52],
                new PresentMessage("After the last seen marker", [], EditedAt: DashboardTime.ToUnixTimeSeconds()));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 5, Guid.NewGuid(), null, [edit])));
        }

        internal void CaptureReactionChanges()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var foreignPeer = new TelegramPeer(TelegramPeerKind.Group, 615);
            var counts = new[] { 3, 4, 1, 0, 2 };
            for (int step = 0; step < counts.Length; step++)
            {
                _captureClock.UtcNow = DashboardTime.AddSeconds(step);
                var set = new ArchiveReactionSet(counts[step] > 0 ? [new(ArchivedReactionKind.Emoji, "👍", counts[step])] : []);
                var reaction = new ReactionObservation(peer, (int)Message, set);
                var outside = new ReactionObservation(foreignPeer, (int)Message, new([new(ArchivedReactionKind.Emoji, "👍", 100)]));
                Guid delivery = Guid.NewGuid();
                var batch = new LiveCaptureBatch(First, step + 1, delivery, null, [outside, reaction, reaction]);
                Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(batch));
                Assert.AreEqual(CaptureCommit.AlreadyCommitted, _archive.CommitLive(batch));
            }
        }

        internal void CaptureRevisionComparisons()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var first = new CapturedMedia(CapturedMediaKind.Photo, 19, "image/jpeg", "proof.jpg", 1200);
            const long time = 1_700_000_000;
            var original = new PresentMessage("First proof", [first], EditedAt: time);
            var changed = original with { Body = "Later proof", EditedAt = time + 1 };
            var formatted = changed with { Entities = [new(ArchivedTextKind.Bold, 0, 5)], EditedAt = time + 2 };
            var replaced = formatted with { Media = [first with { SourceId = 20 }], EditedAt = time + 3 };
            var observations = new[] { original, changed, formatted, replaced }.Select((version, index) =>
                (CaptureInput)new MessageObservation(peer, 18, new SourceTransition(0, 3 + index), [(byte)(index + 2)], version));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null, [.. observations])));
        }

        internal void CaptureCalendarDays()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var first = new DateTimeOffset(2024, 3, 10, 4, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            var second = new DateTimeOffset(2024, 3, 12, 4, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null,
                [new MessageObservation(peer, 18, new SourceTransition(0, 3), [2], new PresentMessage("Before the clock change", [], SentAt: first)),
                 new MessageObservation(peer, 19, new SourceTransition(0, 4), [3], new PresentMessage("After the clock change", [], SentAt: second))])));
        }

        internal void CaptureTags()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var other = new TelegramPeer(TelegramPeerKind.Channel, 411);
            var observations = Enumerable.Range(18, 22).Select((id, index) => (CaptureInput)new MessageObservation(peer, id,
                new SourceTransition(0, 3 + index), [(byte)id], new PresentMessage("Keep (#proof_set).", [], Outgoing: index == 0)))
                .Concat([
                    new MessageObservation(peer, 40, new SourceTransition(0, 25), [40], new PresentMessage("#proof_set_more x#proof_set and proof_set", [])),
                    new MessageObservation(peer, 41, new SourceTransition(0, 26), [41], new PresentMessage("Cost $USD", [])),
                    new MessageObservation(peer, 42, new SourceTransition(0, 27), [42], new PresentMessage("Cost $USDX or #USD", [])),
                    new MessageObservation(other, 18, new SourceTransition(411, 7), [18], new PresentMessage("#proof_set", [])),
                ]).ToArray();
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [new(other, "Synthetic second chat")]));
            var catalog = _archive.ReadTelegramCatalog(First.Scope, 0, "second");
            Assert.IsNotNull(_archive.TrySetTelegramSelection(First.Scope, catalog.Revisions.Desired, [new(catalog.Chats.Single().Id, true)]));
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 1, Guid.NewGuid(), null, [.. observations])));
        }

        internal void CaptureRichReplies()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var original = new MessageObservation(peer, 18, new SourceTransition(0, 3), [2],
                new PresentMessage("Retained original", [], SenderDisplay: "Synthetic sender",
                    Entities: [new(ArchivedTextKind.Spoiler, 0, 8)]));
            var removal = new MessageObservation(peer, 18, new SourceTransition(0, 4), [3], new DeletedMessage());
            var reply = new MessageObservation(peer, 19, new SourceTransition(0, 5), [4],
                new PresentMessage("Reply from A", [], ReplyTo: 18, Entities: [new(ArchivedTextKind.Bold, 0, 5)]));
            var missingReply = new MessageObservation(peer, 20, new SourceTransition(0, 6), [5],
                new PresentMessage("Missing original", [], ReplyTo: 88));
            var edited = new MessageObservation(peer, 19, new SourceTransition(0, 7), [6],
                new PresentMessage("Reply from archive", [], EditedAt: 1_700_000_010, ReplyTo: 18,
                    Entities: [new(ArchivedTextKind.Bold, 0, 5)]));
            var firstSeenEdited = new MessageObservation(peer, 21, new SourceTransition(0, 8), [7],
                new PresentMessage("First seen edited", [], EditedAt: 1_700_000_011,
                    Entities: [new(ArchivedTextKind.Spoiler, 0, 5)]));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null,
                [original, removal, reply, missingReply, edited, firstSeenEdited])));
        }

        internal void CaptureAlbumForwards()
        {
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var photo = new CapturedMedia(CapturedMediaKind.Photo, 19, "image/jpeg", null, 1200,
                DisplayKind: ArchivedMediaKind.Photo, Width: 480, Height: 120);
            var first = new MessageObservation(peer, 18, new SourceTransition(0, 3), [2],
                new PresentMessage("Proofs", [photo], Forward: new(peer, (int)Message), Album: long.MaxValue));
            var second = new MessageObservation(peer, 19, new SourceTransition(0, 4), [3],
                new PresentMessage("", [photo], Album: long.MaxValue));
            var removed = new MessageObservation(peer, 19, new SourceTransition(0, 5), [4], new DeletedMessage());
            var hidden = new MessageObservation(peer, 20, new SourceTransition(0, 6), [5],
                new PresentMessage("Forward", [], Forward: new(new TelegramPeer(TelegramPeerKind.Channel, 12345), 17)));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null,
                [first, second, removed, hidden])));
        }

        internal void CapturePollChanges()
        {
            const long pollId = 4817;
            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var initial = new ArchivedMessageDetail.Poll("Which proof?", true, false, [new("61", "Blue"), new("62", "Green")],
                new(1, [new("61", 1, null), new("62", 0, null)]));
            var message = new MessageObservation(peer, 18, new SourceTransition(0, 3), [2],
                new PresentMessage("", [], Detail: initial, PollId: pollId));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 1, Guid.NewGuid(), null, [message])));
            var partial = new ArchivedMessageDetail.Poll(null, null, true, [], new(3, [new("61", 2, true), new("62", 1, null)]));
            var update = new PollObservation(pollId, peer, 18, partial);
            var other = update with { Peer = new(TelegramPeerKind.Group, 805), Details = partial with { Results = new(99, []) } };
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(First, 2, Guid.NewGuid(), null, [other, update, update])));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(Second, 1, Guid.NewGuid(), null, [update])));
        }

        internal long CaptureCardChangesAndMigration()
        {
            var scope = First.Scope;
            var group = new TelegramPeer(TelegramPeerKind.Group, 99);
            var channel = new TelegramPeer(TelegramPeerKind.Channel, 411);
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(First, [new(channel, "Synthetic new studio")]));
            var catalog = _archive.ReadTelegramCatalog(scope, 0, "new");
            var next = catalog.Chats.Single();
            Assert.IsNotNull(_archive.TrySetTelegramSelection(scope, catalog.Revisions.Desired, [new(next.Id, true)]));
            var authority = _archive.ReadTelegramLivePlan(scope)!.Authority;
            var first = new ArchivedMessageDetail.WebPreview("Example", "First proof", "Earlier caption", "https://example.test", null);
            var second = first with { Title = "Second proof" };
            var unknown = new PresentMessage("Chat migration event", [], Detail: new ArchivedMessageDetail.Service(ArchivedServiceKind.Migration, RelatedId: "9999"));
            var move = new PresentMessage("Chat migration event", [], Sender: new(TelegramPeerKind.User, 50), SenderDisplay: "Synthetic actor",
                Detail: new ArchivedMessageDetail.Service(ArchivedServiceKind.Migration, RelatedId: "411"));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 1, Guid.NewGuid(), null,
                [new MessageObservation(group, 18, new SourceTransition(0, 3), [2], new PresentMessage("Proof", [], Detail: first)),
                 new MessageObservation(group, 18, new SourceTransition(0, 4), [3], new PresentMessage("Proof", [], Detail: second)),
                 new MessageObservation(group, 19, new SourceTransition(0, 5), [4], unknown)])));
            Assert.IsNull(_archive.ReadReaderTimeline(scope, FirstChat, new(ReaderTimelinePage.Latest)).Migration);
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, 2, Guid.NewGuid(), null,
                [new MessageObservation(group, 20, new SourceTransition(0, 6), [5], move),
                 new MessageObservation(channel, 17, new SourceTransition(411, 7), [6], new PresentMessage("Successor proof", []))])));
            return next.Id;
        }

        internal void CaptureMigrationExportReplies()
        {
            var predecessor = new TelegramPeer(TelegramPeerKind.Group, 99);
            var successor = new TelegramPeer(TelegramPeerKind.Channel, 411);
            var authority = _archive.ReadTelegramLivePlan(First.Scope)!.Authority;
            long receipt = _archive.ReadLiveResume(First.Scope).Receipt;
            long sent = DashboardTime.ToUnixTimeSeconds();
            MessageObservation Reply(int id, TelegramPeer target, CapturedReplyQuote? quote = null) =>
                new(successor, id, new(411, id - 10), [(byte)id],
                    new PresentMessage("Synthetic reply", [], SentAt: sent, ReplyTo: 17, ReplyPeer: target, ReplyQuote: quote));
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(new(authority, receipt, Guid.NewGuid(), null,
                [Reply(18, predecessor, new("Captured before the move", [])), Reply(19, successor),
                 Reply(20, new(TelegramPeerKind.Group, 411))])));
        }

        internal (LiveCaptureAuthority, long) Seed(long workspace, long user, string label)
        {
            var registration = _archive.ReadTelegramRegistration(workspace);
            if (registration is null)
            {
                registration = Guid.NewGuid();
                Assert.IsTrue(_archive.TrySaveTelegramRegistration(workspace, null, registration.Value));
            }
            var account = _archive.CreateTelegramAccount(workspace, $"Synthetic {label}");
            Assert.IsNotNull(_archive.TrySaveTelegramAuthorization(account, account.Authorization with
            {
                Generation = 1, TelegramUser = user, Registration = registration, Phase = new TelegramAccountPhase.Connected(false),
            }));

            var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
            var authority = _archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            Assert.IsTrue(_archive.TryPublishTelegramDiscovery(authority, [new DiscoveredTelegramChat(peer, $"Synthetic chat {label}")]));
            var chat = _archive.ReadTelegramCatalog(account.Scope, 0, string.Empty).Chats.Single();
            Assert.IsNotNull(_archive.TrySetTelegramSelection(account.Scope, 0, [new TelegramSelectionEdit(chat.Id, true)]));
            authority = _archive.ReadTelegramLivePlan(account.Scope)!.Authority;
            var observation = new MessageObservation(peer, (int)Message, new SourceTransition(0, 2), [1],
                new PresentMessage($"pebble from {label}", []));
            var batch = new LiveCaptureBatch(authority, 0, Guid.NewGuid(), null, [observation]);
            Assert.AreEqual(CaptureCommit.Committed, _archive.CommitLive(batch));
            return (authority, chat.Id);
        }

        internal async Task InvokeAsync(string operation, Principal principal, long workspace)
        {
            var scope = new AccountArchive(workspace, First.Scope.AccountId);
            var anchor = new ReaderAnchor(FirstChat, Message);
            var revision = new MediaRevisionId(1);
            var reference = new OriginalOperations.OriginalReference(scope, revision,
                new ReaderOriginal(MediaObjectKey.Create(), 0, [], null, null));

            switch (operation)
            {
                case "Reader.Snapshot": Reader.Snapshot(principal, workspace); break;
                case "Reader.Conversation": Reader.Conversation(principal, scope, FirstChat); break;
                case "Reader.Accounts": Reader.Accounts(principal, workspace); break;
                case "Reader.Dashboard": Reader.Dashboard(principal, workspace); break;
                case "Reader.Roster": Reader.Roster(principal, scope, null); break;
                case "Reader.Timeline": Reader.Timeline(principal, scope, FirstChat, new(ReaderTimelinePage.Latest)); break;
                case "Reader.Media": Reader.Media(principal, scope, FirstChat, null); break;
                case "Reader.History": Reader.History(principal, scope, anchor, null); break;
                case "Reader.Retained": Reader.Retained(principal, scope, anchor, 1); break;
                case "Reader.Search": Reader.Search(principal, scope, new("pebble")); break;
                case "Reader.ReadPreferences": Reader.ReadPreferences(principal, workspace); break;
                case "Reader.SavePreferences": Reader.SavePreferences(principal, workspace, new ReaderPreferenceChange.Location(scope.AccountId, FirstChat)); break;
                case "Reader.Storage": Reader.Storage(principal, workspace); break;
                case "Reader.ReadRuntime": Reader.ReadRuntime(principal, workspace); break;
                case "Reader.ReplayAfter": Reader.ReplayAfter(principal, workspace, FirstCursor); break;
                case "Work.ReadJobs": _work.ReadJobs(principal, workspace, scope.AccountId, 0); break;
                case "Work.Snapshot": _work.Snapshot(principal, workspace, scope.AccountId, 0); break;
                case "Work.Retry": _work.Retry(principal, workspace, 1); break;
                case "Work.RecheckStorage": _work.RecheckStorage(principal, workspace, 1); break;
                case "Original.Locate": _originals.Locate(principal, scope, revision); break;
                case "Original.Open": _originals.Open(principal, reference).Dispose(); break;
                case "Original.ReadBlock":
                    new OriginalOperations.OpenOriginal(null!, reference, _archive,
                        offset => _archive.ReadReaderOriginalChunk(scope, revision, reference.Original, offset)).ReadBlock(principal, 0, []);
                    break;
                case "Telegram.Setup": _telegram.Setup(principal, workspace); break;
                case "Telegram.Register": _telegram.Register(principal, workspace, 1, "0123456789abcdef0123456789abcdef"); break;
                case "Telegram.CreateAccount": _telegram.CreateAccount(principal, workspace, "Synthetic create"); break;
                case "Telegram.Begin": _telegram.Begin(principal, scope, "+15550100001"); break;
                case "Telegram.Advance": _telegram.Advance(principal, scope, Guid.NewGuid(), new TelegramLoginAction.Cancel()); break;
                case "Telegram.Control": _telegram.Control(principal, scope, TelegramAccountControl.Pause); break;
                case "Telegram.Discover": await _telegram.DiscoverAsync(principal, scope, false, CancellationToken.None); break;
                case "Policy.ReadSelection": _policy.ReadSelection(principal, scope, 0, string.Empty); break;
                case "Policy.SaveSelection": _policy.SaveSelection(principal, scope, 1, [new TelegramSelectionEdit(FirstChat, false)]); break;
                default: throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
            }
        }

        internal Task RunSourceAsync(string operation, Principal principal, LiveCaptureAuthority authority) => operation switch
        {
            "Capture.Receive" => _capture.ReceiveAsync(principal, authority, null!),
            "Capture.ReceiveChannel" => _capture.ReceiveChannelAsync(principal, authority, null!, new TelegramPeer(TelegramPeerKind.Channel, 99)),
            "Media.Download" => _downloader.DownloadAsync(principal, authority, null!),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };

        public void Dispose()
        {
            _archive.Dispose();
            _root.Delete(recursive: true);
        }

        internal sealed class FixedClock(DateTimeOffset value) : TimeProvider
        {
            internal DateTimeOffset UtcNow { get; set; } = value;
            public override DateTimeOffset GetUtcNow() => UtcNow;
        }
    }
}
