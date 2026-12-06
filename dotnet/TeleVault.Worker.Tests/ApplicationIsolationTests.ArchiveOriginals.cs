using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Assistant;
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
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(authority, [new(second, "Synthetic second chat")]));
        var catalog = archive.ReadTelegramCatalog(authority.Scope, 0, string.Empty);
        long otherChat = catalog.Chats.Single(chat => chat.Id != fixture.FirstChat).Id;
        Assert.IsNotNull(archive.TrySetTelegramSelection(authority.Scope, catalog.Revisions.Desired, [new(otherChat, true)]));
        authority = archive.ReadTelegramLivePlan(authority.Scope)!.Authority;
        Assert.IsTrue(archive.TryApplyTelegramPolicy(authority));
        long account = authority.Scope.AccountId;

        byte[] pdf = LoadSyntheticOriginal("retained-notice.pdf");
        byte[] png = LoadSyntheticOriginal("retained-scan.png");
        fixture.CommitFixtures([
            Attachment(first, 18, 3, 81, "retained-notice.pdf", "application/pdf", pdf.Length),
            Attachment(second, 18, 4, 82, "other-notice.pdf", "application/pdf", pdf.Length),
            Attachment(first, 19, 5, 83, "retained-scan.png", "image/png", png.Length),
        ], authority);
        var downloader = new ArchiveMediaDownloader(archive, store);
        var runtime = AccessAdmission.ResolveRuntime(authority);
        var source = new SharingOriginalSource(pdf, png, splitSecondAt: pdf.Length);
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if (!await downloader.DownloadAsync(runtime, authority, source))
                break;
            Assert.IsLessThan(29, attempt, "Synthetic original transfers did not drain.");
        }
        fixture.CommitFixtures([Attachment(first, 20, 6, 84, "missing-notice.pdf", "application/pdf", pdf.Length)],
            authority, previousReceipt: 2);
        var allowed = Target(fixture.FirstChat, 18);
        var excluded = Target(otherChat, 18);
        var scan = Target(fixture.FirstChat, 19);
        var unavailable = Target(fixture.FirstChat, 20);
        var storedOriginals = fixture.MapOriginals(store);
        var firstOriginal = storedOriginals.Locate(owner, authority.Scope, new(allowed.MediaRevision), new(allowed.Chat, allowed.Message))!;
        var secondOriginal = storedOriginals.Locate(owner, authority.Scope, new(excluded.MediaRevision), new(excluded.Chat, excluded.Message))!;
        Assert.AreEqual(firstOriginal.Original.Key, secondOriginal.Original.Key, "The two chats should refer to the same verified bytes.");

        var connections = new ArchiveConnections(archive);
        var projects = connections.Create(owner, "Projects", [new(account, fixture.FirstChat)]);
        var community = connections.Create(owner, "Community", [new(account, otherChat)]);
        var foreign = connections.Create(PrincipalFixture.Local(WorkspaceB), "Foreign",
            [new(fixture.Second.Scope.AccountId, fixture.SecondChat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, archive), () => McpFixtureOrigin,
            originals: storedOriginals);

        var inline = await ReadAsync(projects, scan);
        Assert.AreEqual("image", Evidence(inline).GetProperty("access").GetString());
        Assert.AreEqual("retained-scan.png", Evidence(inline).GetProperty("filename").GetString());
        Assert.AreEqual("image", inline.GetProperty("content")[1].GetProperty("type").GetString());
        Assert.AreEqual("image/png", inline.GetProperty("content")[1].GetProperty("mimeType").GetString());
        AssertDigest(inline.GetProperty("content")[1].GetProperty("data"), "e2205798610851c857d1e4a88a058339efb6a1caddc97ab966b73fa32a343e94");

        var embedded = await ReadAsync(projects, allowed);
        var evidence = Evidence(embedded);
        Assert.AreEqual("embedded_pdf", evidence.GetProperty("access").GetString());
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
        var followed = await ToolAsync(projects, "archive_read_pdf", new { connection = "Projects", uri });
        AssertDigest(followed.GetProperty("content")[1].GetProperty("resource").GetProperty("blob"),
            "1315175209c86e02e1b5e0dd487f0e93db716ede86a38fc656bd0214d0bd2bb6");
        var native = (await ResourceAsync(projects, uri)).GetProperty("result");
        Assert.AreEqual(0, native.GetProperty("ttlMs").GetInt32());
        Assert.AreEqual("private", native.GetProperty("cacheScope").GetString());
        AssertDigest(native.GetProperty("contents")[0].GetProperty("blob"),
            "1315175209c86e02e1b5e0dd487f0e93db716ede86a38fc656bd0214d0bd2bb6");

        var download = await ReadAsync(projects, allowed, "download");
        Assert.AreEqual("person_download", Evidence(download).GetProperty("access").GetString());
        var url = new Uri(Evidence(download).GetProperty("download").GetString()!);
        Assert.AreEqual(messageLink.AbsolutePath, url.AbsolutePath);
        Assert.AreEqual(FormattableString.Invariant($"?history={allowed.Observation}&original={allowed.MediaRevision}"), url.Query);
        Assert.AreEqual("text", download.GetProperty("content")[1].GetProperty("type").GetString());
        StringAssert.Contains(download.GetProperty("content")[1].GetProperty("text").GetString(), $"]({url.AbsoluteUri})");

        Assert.AreEqual("target_unavailable", Error(await ReadAsync(projects, excluded)));
        Assert.AreEqual("original_unavailable", Error(await ReadAsync(projects, allowed with { MediaRevision = excluded.MediaRevision })));
        Assert.AreEqual("original_unavailable", Error(await ReadAsync(projects, allowed with { Observation = scan.Observation })));
        Assert.AreEqual("original_unavailable", Error(await ReadAsync(projects, unavailable)));
        Assert.AreEqual("connection_mismatch",
            Error(await ToolAsync(foreign, "archive_read_pdf", new { connection = "Foreign", uri })));
        Assert.IsTrue((await ResourceAsync(community, uri)).TryGetProperty("error", out _));
        Assert.AreEqual("other-notice.pdf", Evidence(await ReadAsync(community, excluded)).GetProperty("filename").GetString());

        var reading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Task.Run(() => connections.ReadForDelivery(projects.Credential, (_, _, _, revoked) =>
        {
            reading.SetResult(revoked);
            finishRead.Task.GetAwaiter().GetResult();
            return "Prepared original";
        }));
        Task<ArchiveConnection>? editing = null;
        ArchiveConnection edit;
        try
        {
            var revoked = await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            editing = Task.Run(() => connections.Update(owner, projects.Connection.Id, projects.Connection.Revision, "Projects", true, []));
            edit = await editing.WaitAsync(TimeSpan.FromSeconds(10));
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
            Error(await ToolAsync(projects, "archive_read_pdf", new { connection = "Projects", uri })));
        Assert.IsTrue((await ResourceAsync(projects, uri)).TryGetProperty("error", out _));
        Assert.AreEqual("embedded_pdf", Evidence(await ReadAsync(community, excluded)).GetProperty("access").GetString());
        connections.Update(owner, edit.Id, edit.Revision, "Projects", false, []);
        Assert.AreEqual("connection_unavailable",
            Error(await ToolAsync(projects, "archive_read_pdf", new { connection = "Projects", uri })));
        Assert.IsTrue((await ResourceAsync(projects, uri)).TryGetProperty("error", out _));

        AttachmentTarget Target(long chat, long id)
        {
            var row = archive.ReadReaderTimeline(authority.Scope, chat, new(ReaderTimelinePage.Latest))
                .Rows.Single(row => row.Anchor.Message == id);
            return new(chat, id, row.Observation, row.Media.Single().Id);
        }

        Task<JsonElement> ReadAsync(CreatedArchiveConnection grant, AttachmentTarget target, string delivery = "inspect") =>
            ToolAsync(grant, "archive_original", new
            {
                connection = grant.Connection.Name, account, target.Chat, target.Message, target.Observation, target.MediaRevision, delivery,
            });

        async Task<JsonElement> ToolAsync(CreatedArchiveConnection grant, string name, object arguments) =>
            (await McpOriginalRpcAsync(server, grant.Credential, "tools/call", new { name, arguments })).GetProperty("result");
        Task<JsonElement> ResourceAsync(CreatedArchiveConnection grant, string resourceUri) =>
            McpOriginalRpcAsync(server, grant.Credential, "resources/read", new { uri = resourceUri });

        static MessageObservation Attachment(TelegramPeer peer, int message, int transition, long file, string name, string mime, int bytes) =>
            new(peer, message, new(0, transition), [(byte)transition],
                new PresentMessage("Synthetic attachment notice", [new(CapturedMediaKind.Document, file, mime, name, bytes,
                    ProtectedLocator: [7], DisplayKind: ArchivedMediaKind.File)]));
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

    private static async Task<JsonElement> McpOriginalRpcAsync(ArchiveMcpSession server, string credential, string method, object parameters)
    {
        var @params = JsonSerializer.SerializeToElement(parameters, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.WriteAsString,
        }).EnumerateObject().ToDictionary(item => item.Name, item => (object)item.Value);
        @params["_meta"] = new Dictionary<string, object>
        {
            ["io.modelcontextprotocol/protocolVersion"] = ArchiveMcpSession.ModernVersion,
            ["io.modelcontextprotocol/clientCapabilities"] = new { },
        };
        string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params });
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request + "\n"));
        using var output = new StringWriter();
        await server.ServeAsync(new ArchiveMcpLines(input), output, credential, CancellationToken.None);
        using var response = JsonDocument.Parse(output.ToString());
        return response.RootElement.Clone();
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
