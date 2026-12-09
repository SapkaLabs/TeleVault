using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    private const string ArchiveSettingsPath = "/api/v1/access/archive-connections";

    [TestMethod]
    public async Task McpSettingsControlOneTokenAndDiscoverDefaultAsTheArchiveChanges()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var connections = new ArchiveConnections(archive);
        Uri? origin = null;
        var server = CreateArchiveMcpSession(fixture, connections, viewer: () => origin);
        var browser = new BrowserWorker(fixture.Root,
            (app, access) =>
            {
                app.MapArchiveConnections(access, connections);
                app.MapArchiveMcp(server);
            },
            archive.ReadWorkspaceAccess, fixture.ConfigureAdministrator, () => null, McpFixtureOrigin.Host, 0);
        await browser.StartAsync(CancellationToken.None);
        try
        {
            origin = browser.ViewerOrigin!;
            using var client = new HttpClient { BaseAddress = origin };
            using var mcp = new HttpClient { BaseAddress = origin };
            client.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
            using var anonymous = await client.PostAsync(ArchiveSettingsPath + "/token", null);
            Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var login = await client.PostAsJsonAsync("/api/v1/access/login", new { password = ArchiveFixture.ExportPassword });
            login.EnsureSuccessStatusCode();
            var grant = await login.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", grant.GetProperty("bearer").GetString());
            var initial = await client.GetFromJsonAsync<JsonElement>(ArchiveSettingsPath);
            Assert.AreEqual(new Uri(origin, "/mcp").AbsoluteUri, initial.GetProperty("endpoint").GetString());
            Assert.IsFalse(initial.TryGetProperty("archive_id", out _));
            Assert.IsFalse(initial.GetProperty("has_token").GetBoolean());
            Assert.IsFalse(initial.GetProperty("default_enabled").GetBoolean());
            Assert.AreEqual(0, initial.GetProperty("sources").GetArrayLength());

            using var issue = await client.PostAsync(ArchiveSettingsPath + "/token", null);
            issue.EnsureSuccessStatusCode();
            Assert.IsTrue(issue.Headers.CacheControl!.NoStore);
            var tokenSetup = await issue.Content.ReadFromJsonAsync<JsonElement>();
            string token = tokenSetup.GetProperty("token").GetString()!;
            Assert.IsFalse(tokenSetup.TryGetProperty("archive_id", out _));
            const string initialize = """
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"fixture","version":"1"}}}
                """;
            string discover = McpOriginalRequest("server/discover", new { });
            string list = McpOriginalRequest("tools/list", new { });
            const string version = ArchiveMcpSession.ProtocolVersion;
            using var noToken = await SendMcpAsync(mcp, discover, null, version, "server/discover");
            Assert.AreEqual(HttpStatusCode.Unauthorized, noToken.StatusCode);
            Assert.AreEqual("Bearer", noToken.Headers.WwwAuthenticate.Single().Scheme);
            using var viewerToken = await SendMcpAsync(mcp, discover, client.DefaultRequestHeaders.Authorization.Parameter,
                version, "server/discover");
            Assert.AreEqual(HttpStatusCode.Unauthorized, viewerToken.StatusCode);
            using var wrongOrigin = await SendMcpAsync(mcp, discover, token, version, "server/discover", origin: "https://foreign.example.test");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongOrigin.StatusCode);
            using var noStream = await mcp.GetAsync("/mcp");
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, noStream.StatusCode);
            using var discovery = await SendMcpAsync(mcp, discover, token, version, "server/discover");
            discovery.EnsureSuccessStatusCode();
            Assert.IsFalse(discovery.Headers.Contains("Mcp-Session-Id"));
            var supported = (await discovery.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result").GetProperty("supportedVersions");
            CollectionAssert.AreEqual(new[] { version }, supported.EnumerateArray().Select(item => item.GetString()).ToArray());
            using var tools = await SendMcpAsync(mcp, list, token, version, "tools/list");
            tools.EnsureSuccessStatusCode();
            using var missingVersion = await SendMcpAsync(mcp, initialize, token);
            Assert.AreEqual(HttpStatusCode.BadRequest, missingVersion.StatusCode);
            var headerError = (await missingVersion.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error");
            Assert.AreEqual(-32020, headerError.GetProperty("code").GetInt32());
            foreach (var oldVersion in new[] { "2025-03-26", "2025-06-18", "2025-11-25" })
            {
                using var unsupported = await SendMcpAsync(mcp, initialize, token, oldVersion, "initialize");
                Assert.AreEqual(HttpStatusCode.BadRequest, unsupported.StatusCode);
                var versionError = (await unsupported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error");
                Assert.AreEqual(-32022, versionError.GetProperty("code").GetInt32());
                CollectionAssert.AreEqual(new[] { version }, versionError.GetProperty("data").GetProperty("supported")
                    .EnumerateArray().Select(item => item.GetString()).ToArray());
            }
            using var noHandshake = await SendMcpAsync(mcp, McpOriginalRequest("initialize", new { }),
                token, version, "initialize");
            Assert.AreEqual(HttpStatusCode.NotFound, noHandshake.StatusCode);
            Assert.AreEqual(-32601, (await noHandshake.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("error").GetProperty("code").GetInt32());
            using var malformed = await SendMcpAsync(mcp, "{", token, version, "tools/list");
            Assert.AreEqual(HttpStatusCode.BadRequest, malformed.StatusCode);
            using var oversized = await SendMcpAsync(mcp, new string(' ', 16_385) + list, token);
            Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
            using var mismatch = await SendMcpAsync(mcp, ArchiveToolRequest("archive_sources", new { }),
                token, ArchiveMcpSession.ProtocolVersion, "tools/call", "archive_chats");
            Assert.AreEqual(HttpStatusCode.BadRequest, mismatch.StatusCode);
            Assert.AreEqual(-32020, (await mismatch.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("error").GetProperty("code").GetInt32());
            Assert.AreEqual(0, (await Call("archive_sources", new { })).GetProperty("evidence").GetArrayLength());
            var disabled = await Call("archive_chats", new { sourceId = ArchiveSourceId.Default.Value });
            Assert.AreEqual("target_unavailable", disabled.GetProperty("error").GetString());

            long account = fixture.First.Scope.AccountId;
            long chat = fixture.FirstChat;
            var chats = new[] { new { account, chat } };
            using var create = await client.PostAsJsonAsync(ArchiveSettingsPath + "/sources", new { name = "Projects", chats });
            Assert.AreEqual(HttpStatusCode.Created, create.StatusCode);
            var created = await create.Content.ReadFromJsonAsync<JsonElement>();
            var projects = created.GetProperty("id").GetGuid();
            using var community = await client.PostAsJsonAsync(ArchiveSettingsPath + "/sources", new { name = "Community", chats });
            Assert.AreEqual(HttpStatusCode.Created, community.StatusCode);
            var communityId = (await community.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var discovered = (await Call("archive_sources", new { })).GetProperty("evidence");
            CollectionAssert.AreEquivalent(new[] { projects, communityId },
                discovered.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray());
            using var edit = await client.PutAsJsonAsync(ArchiveSettingsPath + $"/sources/{projects:D}",
                new { name = "Project Notes", revision = 0, chats = Array.Empty<object>() });
            edit.EnsureSuccessStatusCode();
            Assert.AreEqual(projects, (await edit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
            var withdrawn = await Call("archive_history", new { sourceId = projects, account, chat });
            Assert.AreEqual("target_unavailable", withdrawn.GetProperty("error").GetString());
            StringAssert.Contains((await Call("archive_history", new { sourceId = communityId, account, chat })).GetRawText(), "pebble from A");

            using var enable = await client.PutAsJsonAsync(ArchiveSettingsPath + "/default", new { enabled = true });
            enable.EnsureSuccessStatusCode();
            var sourceId = ArchiveSourceId.Default.Value;
            var first = (await Call("archive_chats", new { sourceId })).GetProperty("evidence").GetProperty("chats");
            Assert.AreEqual(1, first.GetArrayLength());
            var newPeers = Enumerable.Range(0, 51).Select(index => new DiscoveredTelegramChat(
                new(index % 2 == 0 ? TelegramPeerKind.Channel : TelegramPeerKind.User, 9_000 + index), $"New {index}")).ToArray();
            Assert.IsTrue(archive.TryPublishTelegramDiscovery(fixture.First, newPeers));
            var catalog = archive.ReadTelegramCatalog(fixture.First.Scope, 0, "");
            var edits = catalog.Chats.Select(peer => new TelegramSelectionEdit(peer.Id, peer.Id != chat)).ToArray();
            Assert.IsNotNull(archive.TrySetTelegramSelection(fixture.First.Scope, catalog.Revisions.Desired, edits));

            var page = (await Call("archive_chats", new { sourceId })).GetProperty("evidence");
            var next = page.GetProperty("next").GetString();
            Assert.IsNotNull(next);
            var later = (await Call("archive_chats", new { sourceId, cursor = next })).GetProperty("evidence");
            var listed = page.GetProperty("chats").EnumerateArray().Concat(later.GetProperty("chats").EnumerateArray()).ToArray();
            Assert.AreEqual(52, listed.Select(row => row.GetProperty("chat").GetString()).Distinct().Count());
            CollectionAssert.AreEquivalent(new[] { "group", "person", "channel" },
                listed.Select(row => row.GetProperty("peerKind").GetString()).Distinct().ToArray());
            StringAssert.Contains((await Call("archive_history", new { sourceId, account, chat })).GetRawText(), "pebble from A");

            using var replace = await client.PostAsync(ArchiveSettingsPath + "/token", null);
            replace.EnsureSuccessStatusCode();
            var replacement = await replace.Content.ReadFromJsonAsync<JsonElement>();
            var former = token;
            token = replacement.GetProperty("token").GetString()!;
            Assert.AreNotEqual(former, token);
            using var replaced = await SendMcpAsync(mcp, list, former);
            Assert.AreEqual(HttpStatusCode.Unauthorized, replaced.StatusCode);
            Assert.AreEqual("invalid_tool_arguments", (await Call("archive_chats", new { sourceId, cursor = next }))
                .GetProperty("error").GetString());
            Assert.IsFalse((await client.GetStringAsync(ArchiveSettingsPath)).Contains(token, StringComparison.Ordinal));
            using (var database = new SqliteConnection($"Data Source={Path.Combine(fixture.Root, "archive.sqlite3")};Pooling=False"))
            {
                database.Open();
                using var change = SqliteArchiveDatabase.Context(database);
                change.Database.ExecuteSql($"""
                    DELETE FROM TelegramAccountGrant WHERE WorkspaceId = 1 AND UserId = 1 AND AccountId = {account};
                    INSERT INTO TelegramChatGrant (WorkspaceId, AccountId, UserId, PeerId) VALUES (1, {account}, 1, {chat});
                    """);
            }
            Assert.AreEqual("target_unavailable", (await Call("archive_history", new { sourceId, account, chat })).GetProperty("error").GetString());
            Assert.AreEqual("target_unavailable", (await Call("archive_history", new { sourceId = communityId, account, chat }))
                .GetProperty("error").GetString());
            using var revoke = await client.DeleteAsync(ArchiveSettingsPath + "/token");
            Assert.AreEqual(HttpStatusCode.NoContent, revoke.StatusCode);
            using var revoked = await SendMcpAsync(mcp, list, token);
            Assert.AreEqual(HttpStatusCode.Unauthorized, revoked.StatusCode);

            async Task<JsonElement> Call(string tool, object args)
            {
                using var response = await SendMcpAsync(mcp, ArchiveToolRequest(tool, args), token,
                    ArchiveMcpSession.ProtocolVersion, "tools/call", tool);
                response.EnsureSuccessStatusCode();
                Assert.AreEqual("application/json", response.Content.Headers.ContentType!.MediaType);
                return ParseArchiveToolResult(await response.Content.ReadAsStringAsync());
            }
        }
        finally { await browser.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task McpUpgradeClearsLegacyAccessAndTopicsAndPreservesRetainedArchive()
    {
        using var fixture = new ArchiveFixture();
        var sample = fixture.CaptureOfflineExportFixture();
        const string legacyToken = "1111111111111111111111111111111111111111111111111111111111111111";
        var legacySource = Guid.NewGuid();
        var legacyTopic = Guid.NewGuid();
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        long observation = fixture.Metadata.ReadReaderHistory(scope, anchor, null).Revisions.Single().Id;
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(fixture.Root, "archive.sqlite3")};Pooling=False"))
        {
            connection.Open();
            using var predecessor = SqliteArchiveDatabase.Context(connection);
            predecessor.GetService<IMigrator>().Migrate("20261203100000_ArchiveTopics");
            string digest = Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(legacyToken)));
            const string checkpoint = """[{"prior":"synthetic"}]""";
            predecessor.Database.ExecuteSql($"""
                INSERT INTO ApplicationUser (Id) VALUES (900);
                INSERT INTO WorkspaceMembership (WorkspaceId, UserId, Active, Role, Revision) VALUES (1, 900, 1, 3, 0);
                INSERT INTO TelegramChatGrant (WorkspaceId, AccountId, UserId, PeerId) VALUES (1, {scope.AccountId}, 900, {anchor.Chat});
                INSERT INTO ArchiveClientGrant (Id, WorkspaceId, CredentialDigest, Name, NormalizedName, OwnerId, ReaderId)
                VALUES ({legacySource}, 1, {digest}, 'Legacy', 'LEGACY', 1, 900);
                INSERT INTO ArchiveTopic (WorkspaceId, OwnerId, Id, Name, Connections, Delivered, Confirmations)
                VALUES (1, 1, {legacyTopic}, 'Old topic', '[]', {checkpoint}, '[]');
                """);
        }

        var archive = fixture.ReopenArchive();
        Assert.IsNull(archive.ReadWorkspaceAccess(WorkspaceA, 900));
        var connections = new ArchiveConnections(archive);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var settings = connections.Settings(owner);
        Assert.IsFalse(settings.HasToken);
        Assert.IsFalse(settings.DefaultEnabled);
        Assert.IsEmpty(settings.Sources);
        Assert.IsEmpty(new ArchiveTopics(archive, connections).List(owner));

        var reader = new ReaderOperations(archive, sample.Store, "1.0.0", fixture.Root);
        var server = new ArchiveMcpSession(connections, new(reader, archive), () => McpFixtureOrigin,
            new(archive, connections), new(archive, sample.Store));
        Assert.ThrowsExactly<ArchiveConnectionUnavailableException>(() => connections.OpenClientSession(legacyToken));
        string token = connections.IssueToken(owner);
        var source = connections.Create(owner, "Projects", [new(scope.AccountId, anchor.Chat)]);
        var sourceId = source.Id;
        var read = await CallArchiveMcpAsync(server, token, "archive_post", new { sourceId,
            account = scope.AccountId, chat = anchor.Chat, message = anchor.Message, observation });
        StringAssert.Contains(read.GetProperty("evidence").GetProperty("text").GetString(), "printed text");
        string reference = read.GetProperty("evidence").GetProperty("attachments")[0].GetProperty("reference").GetString()!;
        var original = await McpOriginalRpcAsync(server, token, "resources/read", new { uri = reference });
        CollectionAssert.AreEqual(sample.Bytes, original.GetProperty("result").GetProperty("contents")[0].GetProperty("blob").GetBytesFromBase64());
        string legacyUri = $"televault-original://{legacySource:N}/{scope.AccountId}/{anchor.Chat}/{anchor.Message}/{observation}/{sample.Recording.Value}";
        Assert.IsTrue((await McpOriginalRpcAsync(server, token, "resources/read", new { uri = legacyUri })).TryGetProperty("error", out _));
    }
}
