using System.Security.Cryptography;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public async Task McpReadsExactOriginalsAndRechecksSharedFileReferencesAfterGrantChanges()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var store = fixture.CreateBinaryStore();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var authority = fixture.First;
        var first = new TelegramPeer(TelegramPeerKind.Group, 99);
        var second = new TelegramPeer(TelegramPeerKind.Group, 8_001);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new(first, "Workshop"), new(second, "Synthetic second chat")]));
        var catalog = archive.ReadTelegramCatalog(authority.Scope, 0, string.Empty);
        long otherChat = catalog.Chats.Single(chat => chat.Id != fixture.FirstChat).Id;
        Assert.IsNotNull(archive.TrySetTelegramSelection(authority.Scope, catalog.Revisions.Desired, [new(otherChat, true)]));
        authority = archive.ReadTelegramLivePlan(authority.Scope)!.Authority;
        Assert.IsTrue(archive.TryApplyTelegramPolicy(authority));
        long account = authority.Scope.AccountId;

        byte[] pdf = LoadSyntheticOriginal("retained-notice.pdf");
        byte[] png = LoadSyntheticOriginal("retained-scan.png");
        byte[] audio = "OggS synthetic recording"u8.ToArray();
        fixture.CommitFixtures([
            Attachment(first, 18, 3, 81, "retained-notice.pdf", "application/pdf", pdf.Length),
            Attachment(second, 18, 4, 82, "other-notice.pdf", "application/pdf", pdf.Length),
            Attachment(first, 19, 5, 83, "retained-scan.png", "image/png", png.Length),
            Attachment(first, 22, 6, 86, "recording.ogg", "audio/ogg", audio.Length, ArchivedMediaKind.Voice),
        ], authority);
        var downloader = new ArchiveMediaDownloader(archive, store);
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var source = new McpOriginalSource(new() { [81] = pdf, [82] = pdf, [83] = png, [86] = audio });
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if (!await downloader.DownloadAsync(runtime, authority, source))
                break;
            Assert.IsLessThan(29, attempt, "Synthetic original transfers did not drain.");
        }
        fixture.CommitFixtures([
            new MessageObservation(first, 20, new(0, 7), [7], new PresentMessage("Two pending files", [
                new(CapturedMediaKind.Document, 84, "application/pdf", "missing-notice.pdf", pdf.Length, ProtectedLocator: [7]),
                new(CapturedMediaKind.Document, 85, "application/pdf", "missing-guide.pdf", pdf.Length, ProtectedLocator: [7]),
            ])),
            new MessageObservation(first, 21, new(0, 8), [8], new PresentMessage("Open the workshop guide", [],
                Entities: [new(ArchivedTextKind.TextUrl, 9, 14, "https://guide.example.test/workshop")])),
        ], authority, previousReceipt: 2);
        var allowed = Target(fixture.FirstChat, 18);
        var excluded = Target(otherChat, 18);
        var scan = Target(fixture.FirstChat, 19);
        var unavailable = Target(fixture.FirstChat, 20);
        var recording = Target(fixture.FirstChat, 22);
        var storedOriginals = fixture.MapOriginals(store);
        var firstOriginal = storedOriginals.Locate(owner, authority.Scope, new(allowed.MediaRevision), new(allowed.Chat, allowed.Message))!;
        var secondOriginal = storedOriginals.Locate(owner, authority.Scope, new(excluded.MediaRevision), new(excluded.Chat, excluded.Message))!;
        Assert.AreEqual(firstOriginal.Original.Key, secondOriginal.Original.Key, "The two chats should refer to the same verified bytes.");

        var connections = new ArchiveConnections(archive);
        string token = connections.IssueToken(owner);
        var projects = connections.Create(owner, "Projects", [new(account, fixture.FirstChat)]);
        var community = connections.Create(owner, "Community", [new(account, fixture.FirstChat), new(account, otherChat)]);
        var foreignOwner = PrincipalFixture.Local(WorkspaceB);
        string foreignToken = connections.IssueToken(foreignOwner);
        var foreign = connections.Create(foreignOwner, "Foreign",
            [new(fixture.Second.Scope.AccountId, fixture.SecondChat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, archive), () => McpFixtureOrigin,
            new(archive, connections), storedOriginals);

        var browser = new BrowserWorker(fixture.Root, (app, _) => app.MapArchiveMcp(server),
            archive.ReadWorkspaceAccess, fixture.ConfigureAdministrator, () => null, McpFixtureOrigin.Host, 0);
        await browser.StartAsync(CancellationToken.None);
        using var client = new HttpClient { BaseAddress = browser.ViewerOrigin };
        try
        {
            var inline = await ReadAsync(projects, scan);
            Assert.AreEqual("available", Evidence(inline).GetProperty("availability").GetString());
            Assert.AreEqual("retained-scan.png", Evidence(inline).GetProperty("filename").GetString());
            Assert.AreEqual("image", inline.GetProperty("content")[1].GetProperty("type").GetString());
            Assert.AreEqual("image/png", inline.GetProperty("content")[1].GetProperty("mimeType").GetString());
            AssertDigest(inline.GetProperty("content")[1].GetProperty("data"), "e2205798610851c857d1e4a88a058339efb6a1caddc97ab966b73fa32a343e94");

            var embedded = await ReadAsync(projects, allowed);
            var evidence = Evidence(embedded);
            Assert.AreEqual("embedded_original", evidence.GetProperty("access").GetString());
            Assert.AreEqual("retained-notice.pdf", evidence.GetProperty("filename").GetString());
            Assert.AreEqual(allowed.Observation.ToString(System.Globalization.CultureInfo.InvariantCulture),
                evidence.GetProperty("observation").GetString());
            var messageLink = new Uri(evidence.GetProperty("sourceMessage").GetString()!);
            Assert.AreEqual(new ReaderArchivedLinkTarget(account, allowed.Chat, allowed.Message, null),
                fixture.Reader.ResolveArchivedMessageLink(owner, Guid.ParseExact(messageLink.Segments[^1], "N")));
            AssertDigest(embedded.GetProperty("content")[1].GetProperty("resource").GetProperty("blob"),
                "1315175209c86e02e1b5e0dd487f0e93db716ede86a38fc656bd0214d0bd2bb6");

            var linked = await ReadAsync(projects, allowed, "link");
            string uri = Evidence(linked).GetProperty("resourceUri").GetString()!;
            Assert.AreEqual("resource_link", linked.GetProperty("content")[1].GetProperty("type").GetString());
            var followed = await ToolAsync("archive_read_media", new { sourceId = projects.Id, uri });
            AssertDigest(followed.GetProperty("content")[1].GetProperty("resource").GetProperty("blob"),
                "1315175209c86e02e1b5e0dd487f0e93db716ede86a38fc656bd0214d0bd2bb6");
            var native = (await ResourceAsync(token, uri)).GetProperty("result");
            Assert.AreEqual(0, native.GetProperty("ttlMs").GetInt32());
            Assert.AreEqual("private", native.GetProperty("cacheScope").GetString());
            AssertDigest(native.GetProperty("contents")[0].GetProperty("blob"),
                "1315175209c86e02e1b5e0dd487f0e93db716ede86a38fc656bd0214d0bd2bb6");

            var download = await ReadAsync(projects, allowed, "download");
            Assert.AreEqual("linked_original", Evidence(download).GetProperty("access").GetString());
            var url = new Uri(Evidence(download).GetProperty("download").GetString()!);
            Assert.AreEqual(messageLink.AbsolutePath, url.AbsolutePath);
            Assert.AreEqual(FormattableString.Invariant($"?history={allowed.Observation}&original={allowed.MediaRevision}"), url.Query);
            var files = Evidence(await ToolAsync("archive_post", new { sourceId = projects.Id, account,
                chat = unavailable.Chat, message = unavailable.Message, observation = unavailable.Observation })).GetProperty("attachments");
            Assert.AreEqual(2, files.GetArrayLength());
            var textRow = archive.ReadReaderTimeline(authority.Scope, fixture.FirstChat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == 21);
            var text = Evidence(await ToolAsync("archive_post", new { sourceId = projects.Id, account, chat = fixture.FirstChat,
                message = 21, observation = textRow.Observation }));
            Assert.AreEqual("Open the workshop guide", text.GetProperty("text").GetString());
            Assert.AreEqual("https://guide.example.test/workshop", text.GetProperty("links")[0].GetProperty("url").GetString());
            Assert.AreEqual(0, text.GetProperty("attachments").GetArrayLength());

            Assert.AreEqual("target_unavailable", Error(await ReadAsync(projects, excluded)));
            Assert.AreEqual("target_unavailable", Error(await ReadAsync(projects, allowed with { MediaRevision = excluded.MediaRevision })));
            Assert.AreEqual("target_unavailable", Error(await ReadAsync(projects, allowed with { Observation = scan.Observation })));
            Assert.AreEqual("unavailable", Evidence(await ReadAsync(projects, unavailable)).GetProperty("availability").GetString());
            var legacy = $"televault-original://{projects.Id:N}/{account}/{allowed.Chat}/{allowed.Message}/{allowed.Observation}/{allowed.MediaRevision}";
            Assert.IsTrue((await ResourceAsync(token, legacy)).TryGetProperty("error", out _));
            Assert.AreEqual("source_mismatch", Error(await ToolAsync("archive_read_media", new { sourceId = community.Id, uri })));
            Assert.IsTrue((await ResourceAsync(foreignToken, uri)).TryGetProperty("error", out _));
            Assert.AreEqual("source_mismatch", Error(await ToolAsync("archive_read_media", new { sourceId = foreign.Id, uri }, foreignToken)));
            Assert.AreEqual("other-notice.pdf", Evidence(await ReadAsync(community, excluded)).GetProperty("filename").GetString());

            var beforeWorker = await ReadAsync(projects, recording);
            Assert.AreEqual(0, Evidence(beforeWorker).GetProperty("workerOutputs").GetArrayLength());
            CollectionAssert.AreEqual(audio, beforeWorker.GetProperty("content")[1].GetProperty("resource").GetProperty("blob").GetBytesFromBase64());
            var worker = new RetainedTranscripts(archive);
            Assert.IsNotNull(worker.Admit(runtime, authority, new(recording.MediaRevision), Guid.NewGuid(), null,
                new(TranscriptState.Available, "Synthetic worker", "Workshop audio transcript", "en")));
            var withWorker = await ReadAsync(projects, recording);
            CollectionAssert.AreEqual(audio, withWorker.GetProperty("content")[1].GetProperty("resource").GetProperty("blob").GetBytesFromBase64());
            string transcriptUri = Evidence(withWorker).GetProperty("workerOutputs")[0].GetProperty("uri").GetString()!;
            var transcript = (await ResourceAsync(token, transcriptUri)).GetProperty("result").GetProperty("contents")[0];
            Assert.AreEqual("Workshop audio transcript", transcript.GetProperty("text").GetString());

            var publishedScan = storedOriginals.Locate(owner, authority.Scope, new(scan.MediaRevision), new(scan.Chat, scan.Message))!;
            store.DeleteErasedObject(publishedScan.Original.Key);
            Assert.AreEqual("unavailable", Evidence(await ReadAsync(projects, scan)).GetProperty("availability").GetString());

            var reading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = Task.Run(() => connections.ReadSourceForDelivery(token, new(projects.Id), (_, _, revoked) =>
            {
                reading.SetResult(revoked);
                finishRead.Task.GetAwaiter().GetResult();
                return "Prepared original";
            }));
            Task<ArchiveSource>? editing = null;
            try
            {
                var revoked = await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
                editing = Task.Run(() => connections.Update(owner, projects.Id, projects.Revision, "Projects", []));
                _ = await editing.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(revoked.IsCancellationRequested);
            }
            finally
            {
                finishRead.SetResult();
                using var suppressed = await pending;
                if (editing is not null)
                    await editing;
                Assert.ThrowsExactly<OperationCanceledException>(suppressed.Admit);
            }
            Assert.AreEqual("target_unavailable",
                Error(await ToolAsync("archive_read_media", new { sourceId = projects.Id, uri })));
            Assert.IsTrue((await ResourceAsync(token, uri)).TryGetProperty("error", out _));
            Assert.AreEqual("embedded_original", Evidence(await ReadAsync(community, allowed)).GetProperty("access").GetString());
            Assert.AreEqual("embedded_original", Evidence(await ReadAsync(community, excluded)).GetProperty("access").GetString());
            Assert.IsTrue((await ResourceAsync(token, transcriptUri)).TryGetProperty("error", out _));
            string communityTranscript = Evidence(await ReadAsync(community, recording)).GetProperty("workerOutputs")[0].GetProperty("uri").GetString()!;
            Assert.AreEqual("Workshop audio transcript", (await ResourceAsync(token, communityTranscript)).GetProperty("result")
                .GetProperty("contents")[0].GetProperty("text").GetString());
            connections.RevokeToken(owner);
            using var deniedTool = await SendMcpAsync(client, McpOriginalRequest("tools/call",
                new { name = "archive_read_media", arguments = new { sourceId = projects.Id, uri } }),
                token, ArchiveMcpSession.ProtocolVersion, "tools/call", "archive_read_media");
            Assert.AreEqual(HttpStatusCode.Unauthorized, deniedTool.StatusCode);
            using var deniedResource = await SendMcpAsync(client, McpOriginalRequest("resources/read", new { uri }),
                token, ArchiveMcpSession.ProtocolVersion, "resources/read", uri);
            Assert.AreEqual(HttpStatusCode.Unauthorized, deniedResource.StatusCode);
            Assert.AreEqual("", await deniedResource.Content.ReadAsStringAsync());
        }
        finally { await browser.StopAsync(CancellationToken.None); }

        AttachmentTarget Target(long chat, long id)
        {
            var row = archive.ReadReaderTimeline(authority.Scope, chat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == id);
            return new(chat, id, row.Observation, row.Media[0].Id);
        }

        Task<JsonElement> ReadAsync(ArchiveSource source, AttachmentTarget target, string delivery = "inspect") =>
            ToolAsync("archive_original", new
            {
                sourceId = source.Id, account, target.Chat, target.Message, target.Observation, target.MediaRevision, delivery,
            });

        async Task<JsonElement> ToolAsync(string name, object arguments, string? userToken = null) =>
            (await SendAsync(userToken ?? token, "tools/call", new { name, arguments }, name)).GetProperty("result");

        Task<JsonElement> ResourceAsync(string userToken, string resourceUri) =>
            SendAsync(userToken, "resources/read", new { uri = resourceUri }, resourceUri);

        async Task<JsonElement> SendAsync(string userToken, string method, object parameters, string name)
        {
            using var reply = await SendMcpAsync(client, McpOriginalRequest(method, parameters), userToken,
                ArchiveMcpSession.ProtocolVersion, method, name);
            reply.EnsureSuccessStatusCode();
            using var rpc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
            return rpc.RootElement.Clone();
        }

        static MessageObservation Attachment(TelegramPeer peer, int message, int transition, long file, string name, string mime, int bytes,
            ArchivedMediaKind kind = ArchivedMediaKind.File) =>
            new(peer, message, new(0, transition), [(byte)transition],
                new PresentMessage("Synthetic attachment notice", [new(CapturedMediaKind.Document, file, mime, name, bytes,
                    ProtectedLocator: [7], DisplayKind: kind)]));
    }

    [TestMethod]
    public async Task McpReadsLargeOriginalInVerifiedPartsThroughTheSameSource()
    {
        using var fixture = new ArchiveFixture();
        byte[] bytes = Enumerable.Range(0, OriginalOperations.AssistantByteLimit + 79).Select(index => (byte)(index % 251)).ToArray();
        var sample = fixture.CaptureOfflineExportFixture(sample: (bytes,
            new(CapturedMediaKind.Document, 98, "application/octet-stream", "synthetic.bin", bytes.Length,
                ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.File)));
        var scope = fixture.First.Scope;
        var chat = fixture.FirstChat;
        var row = fixture.Metadata.ReadReaderHistory(scope, new(chat, 19), null).Revisions.Single();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var connections = new ArchiveConnections(fixture.Metadata);
        string token = connections.IssueToken(owner);
        var sourceId = connections.Create(owner, "Projects", [new(scope.AccountId, chat)]).Id;
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin,
            new(fixture.Metadata, connections), fixture.MapOriginals(sample.Store));
        var post = await CallArchiveMcpAsync(server, token, "archive_post", new
        {
            sourceId, account = scope.AccountId, chat, message = 19, observation = row.Id,
        });
        string uri = post.GetProperty("evidence").GetProperty("attachments")[0].GetProperty("reference").GetString()!;
        var first = await Page(new { sourceId, uri });
        var next = Evidence(first).GetProperty("nextOffset").GetString();
        Assert.AreEqual(OriginalOperations.AssistantByteLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), next);
        var end = await Page(new { sourceId, uri, offset = next });
        Assert.IsFalse(Evidence(end).TryGetProperty("nextOffset", out _));
        CollectionAssert.AreEqual(bytes, Bytes(first).Concat(Bytes(end)).ToArray());

        var unaligned = await Page(new { sourceId, uri, offset = 7 });
        CollectionAssert.AreEqual(bytes.Skip(7).Take(OriginalOperations.AssistantByteLimit).ToArray(), Bytes(unaligned));

        async Task<JsonElement> Page(object arguments) =>
            (await McpOriginalRpcAsync(server, token, "tools/call", new { name = "archive_read_media", arguments })).GetProperty("result");
        static byte[] Bytes(JsonElement page) => page.GetProperty("content")[1].GetProperty("resource").GetProperty("blob").GetBytesFromBase64();
    }

    [TestMethod]
    public async Task McpCompressedResourceReportsBusyAndCanBeRetried()
    {
        using var fixture = new ArchiveFixture();
        var bytes = Enumerable.Repeat((byte)'A', 4096).ToArray();
        var sample = fixture.CaptureOfflineExportFixture(sample: (bytes,
            new(CapturedMediaKind.Document, 98, "application/octet-stream", "synthetic.bin", bytes.Length,
                ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.File)));
        var archive = fixture.ReopenArchive(out var database);
        var authority = fixture.First;
        var owner = PrincipalFixture.Local(WorkspaceA);
        using var compressed = new MemoryStream();
        using (var encoder = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            encoder.Write(bytes);
        var manifest = archive.FindAvailableOriginal(authority.Scope, sample.Recording)!;
        Assert.IsTrue(archive.TryRetainCompressedCopy(authority, sample.Recording, Guid.NewGuid(), manifest, compressed.ToArray()));

        var connections = new ArchiveConnections(archive);
        string token = connections.IssueToken(owner);
        long account = authority.Scope.AccountId;
        long chat = fixture.FirstChat;
        var sourceId = connections.Create(owner, "Projects", [new(account, chat)]).Id;
        var row = archive.ReadReaderHistory(authority.Scope, new(chat, 19), null).Revisions.Single();
        var reader = new ReaderOperations(archive, sample.Store, "1.0.0", fixture.Root);
        var server = new ArchiveMcpSession(connections, new(reader, archive), () => McpFixtureOrigin,
            new(archive, connections), new(archive, sample.Store));
        var attachment = await CallArchiveMcpAsync(server, token, "archive_original",
            new { sourceId, account, chat, message = 19, observation = row.Id, mediaRevision = sample.Recording.Value, delivery = "link" });
        string uri = attachment.GetProperty("evidence").GetProperty("workerOutputs")[0].GetProperty("uri").GetString()!;

        var browser = new BrowserWorker(fixture.Root, (app, _) => app.MapArchiveMcp(server),
            archive.ReadWorkspaceAccess, fixture.ConfigureAdministrator, () => null, McpFixtureOrigin.Host, 0);
        await browser.StartAsync(CancellationToken.None);
        using var client = new HttpClient { BaseAddress = browser.ViewerOrigin };
        using var release = new ManualResetEventSlim();
        using var entered = new CountdownEvent(4);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var reads = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() => database.ReadViewer(_ =>
        {
            entered.Signal();
            return release.Wait(TimeSpan.FromSeconds(10));
        }, CancellationToken.None), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try
        {
            try
            {
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
                var blocked = await ReadResponse();
                Assert.AreEqual("Archive busy", blocked.GetProperty("error").GetProperty("message").GetString());
            }
            finally
            {
                release.Set();
                await Task.WhenAll(reads);
            }

            var response = await ReadResponse();
            var resource = response.GetProperty("result").GetProperty("contents")[0];
            Assert.AreEqual("application/gzip", resource.GetProperty("mimeType").GetString());
            using var stream = new MemoryStream(resource.GetProperty("blob").GetBytesFromBase64());
            using var decoder = new GZipStream(stream, CompressionMode.Decompress);
            using var restored = new MemoryStream();
            await decoder.CopyToAsync(restored);
            CollectionAssert.AreEqual(bytes, restored.ToArray());
        }
        finally { await browser.StopAsync(CancellationToken.None); }

        async Task<JsonElement> ReadResponse()
        {
            string request = McpOriginalRequest("resources/read", new { uri });
            using var reply = await SendMcpAsync(client, request, token, ArchiveMcpSession.ProtocolVersion,
                "resources/read", uri, cancellation: deadline.Token);
            reply.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(deadline.Token));
            return document.RootElement.Clone();
        }
    }

    private sealed class McpOriginalSource(Dictionary<long, byte[]> originals) : ITelegramOriginalSource
    {
        public Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
        {
            var bytes = originals[request.SourceId];
            int end = (int)Math.Min(bytes.Length, offset + MediaChunk.MaximumLength);
            return Task.FromResult(new TelegramOriginalChunk(bytes[(int)offset..end], end == bytes.Length, [7]));
        }
    }

    private static byte[] LoadSyntheticOriginal(string filename)
    {
        using var resource = typeof(ApplicationIsolationTests).Assembly
            .GetManifestResourceStream($"TeleVault.Worker.Tests.Fixtures.ArchiveOriginals.{filename}")
            ?? throw new InvalidOperationException("Synthetic test resource was not built.");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static async Task<JsonElement> McpOriginalRpcAsync(ArchiveMcpSession server, string credential, string method,
        object parameters, CancellationToken cancellation = default)
    {
        string request = McpOriginalRequest(method, parameters);
        var body = await RunMcpRpcAsync(server, credential, request, cancellation);
        using var response = JsonDocument.Parse(body);
        return response.RootElement.Clone();
    }

    private static string McpOriginalRequest(string method, object parameters)
    {
        var @params = JsonSerializer.SerializeToElement(parameters, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.WriteAsString,
        }).EnumerateObject().ToDictionary(item => item.Name, item => (object)item.Value);
        @params["_meta"] = new Dictionary<string, object>
        {
            ["io.modelcontextprotocol/protocolVersion"] = ArchiveMcpSession.ProtocolVersion,
            ["io.modelcontextprotocol/clientCapabilities"] = new { },
        };
        return JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params });
    }

    private static JsonElement OriginalResultBody(JsonElement result)
    {
        using var body = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        return body.RootElement.Clone();
    }

    private static JsonElement Evidence(JsonElement result) => OriginalResultBody(result).GetProperty("evidence");
    private static string? Error(JsonElement result) => OriginalResultBody(result).GetProperty("error").GetString();
    private static void AssertDigest(JsonElement bytes, string hash) =>
        Assert.AreEqual(hash, Convert.ToHexStringLower(SHA256.HashData(bytes.GetBytesFromBase64())));

    private sealed record AttachmentTarget(long Chat, long Message, long Observation, long MediaRevision);
}
