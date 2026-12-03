using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    private static readonly Uri McpFixtureOrigin = new("http://synthetic-archive.localhost:41234");

    [TestMethod]
    public async Task McpReadsOnlyTheCurrentGrantAndReturnsViewerCitations()
    {
        using var fixture = new ArchiveFixture();
        var connections = new ArchiveConnections(fixture.Metadata);
        var owner = PrincipalFixture.Local(WorkspaceA);
        var otherOwner = PrincipalFixture.Local(WorkspaceB);
        long account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        Assert.AreEqual(account, fixture.Second.Scope.AccountId);
        Assert.AreEqual(chat, fixture.SecondChat);
        var projects = connections.Create(owner, "Projects", [new(account, chat)]);
        var community = connections.Create(otherOwner, "Community", [new(account, chat)]);
        var (excluded, excludedChat) = fixture.Seed(WorkspaceA, 103, "Excluded");
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin);

        var chats = await CallArchiveMcpAsync(server, projects.Credential, "archive_chats", new { });
        Assert.HasCount(1, chats.GetProperty("evidence").EnumerateArray().ToArray());
        Assert.AreEqual("Synthetic chat A", chats.GetProperty("evidence")[0].GetProperty("name").GetString());
        var search = await CallArchiveMcpAsync(server, projects.Credential, "archive_search", new { account, chat, query = "pebble" });
        var hit = search.GetProperty("evidence").GetProperty("messages")[0];
        StringAssert.Contains(hit.GetProperty("text").GetString(), "pebble from A");
        var citation = new Uri(hit.GetProperty("citation").GetString()!);
        var handle = Guid.ParseExact(citation.Segments[^1], "N");
        Assert.AreEqual(new ReaderArchivedLinkTarget(account, chat, Message, null), fixture.Reader.ResolveArchivedMessageLink(owner, handle));
        var context = await CallArchiveMcpAsync(server, projects.Credential, "archive_history", new { account, chat, message = Message, direction = "around" });
        Assert.AreEqual("pebble from A", context.GetProperty("evidence").GetProperty("messages")[0].GetProperty("text").GetString());
        var other = await CallArchiveMcpAsync(server, community.Credential, "archive_search", new { account, chat, query = "pebble" });
        StringAssert.Contains(other.GetRawText(), "pebble from B");
        Assert.IsFalse(other.GetRawText().Contains("pebble from A", StringComparison.Ordinal));
        var foreignLink = await CallArchiveMcpAsync(server, community.Credential, "archive_citation", new { handle = handle.ToString("N") });
        Assert.AreEqual("target_unavailable", foreignLink.GetProperty("error").GetString());

        var hidden = await CallArchiveMcpAsync(server, projects.Credential, "archive_history", new { account = excluded.Scope.AccountId, chat = excludedChat });
        Assert.AreEqual("target_unavailable", hidden.GetProperty("error").GetString());
        var revised = connections.Update(owner, projects.Connection.Id, 0, "Projects", true, [new(excluded.Scope.AccountId, excludedChat)]);
        var stalePage = await CallArchiveMcpAsync(server, projects.Credential, "archive_history",
            new { account, chat, message = Message, direction = "before" });
        Assert.AreEqual("target_unavailable", stalePage.GetProperty("error").GetString());
        var staleLink = await CallArchiveMcpAsync(server, projects.Credential, "archive_citation", new { handle = handle.ToString("N") });
        Assert.AreEqual("target_unavailable", staleLink.GetProperty("error").GetString());
        var added = await CallArchiveMcpAsync(server, projects.Credential, "archive_history", new { account = excluded.Scope.AccountId, chat = excludedChat });
        StringAssert.Contains(added.GetRawText(), "pebble from Excluded");
        connections.Update(owner, revised.Id, revised.Revision, revised.Name, false, []);
        var revoked = await CallArchiveMcpAsync(server, projects.Credential, "archive_chats", new { });
        Assert.AreEqual("connection_unavailable", revoked.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task McpDistinguishesAQuietSearchFromKnownCaptureGaps()
    {
        using var fixture = new ArchiveFixture();
        var connections = new ArchiveConnections(fixture.Metadata);
        long account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        var connection = connections.Create(PrincipalFixture.Local(WorkspaceA), "Projects", [new(account, chat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin);
        var query = new { account, chat, query = "missing" };
        var quiet = (await CallArchiveMcpAsync(server, connection.Credential, "archive_search", query)).GetProperty("evidence");
        Assert.AreEqual("no_matches", quiet.GetProperty("evidence").GetString());
        Assert.AreEqual("completeness_unverified", quiet.GetProperty("coverage").GetString());
        Assert.AreEqual(CaptureCommit.Committed, fixture.Metadata.CommitLive(new(fixture.First, 1, Guid.NewGuid(), null, [], CaptureCoverage.Interrupted)));
        var uncertain = (await CallArchiveMcpAsync(server, connection.Credential, "archive_search", query)).GetProperty("evidence");
        Assert.AreEqual("no_matches", uncertain.GetProperty("evidence").GetString());
        Assert.AreEqual("known_account_capture_gap", uncertain.GetProperty("coverage").GetString());
    }

    [TestMethod]
    public async Task McpCanDiscoverModernToolsAndListThemAfterTheLegacyHandshake()
    {
        using var fixture = new ArchiveFixture();
        var server = new ArchiveMcpSession(new(fixture.Metadata), new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin);
        const string requests = """
            {"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}
            {"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}
            {"jsonrpc":"2.0","method":"notifications/initialized"}
            {"jsonrpc":"2.0","id":3,"method":"tools/list"}
            """;
        using var input = new StringReader(requests + "\n");
        using var output = new StringWriter();
        await server.ServeAsync(input, output, string.Empty, CancellationToken.None);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(3, lines);
        using var discovery = JsonDocument.Parse(lines[0]);
        using var initialized = JsonDocument.Parse(lines[1]);
        using var listed = JsonDocument.Parse(lines[2]);
        Assert.AreEqual(ArchiveMcpSession.ModernVersion, discovery.RootElement.GetProperty("result").GetProperty("supportedVersions")[0].GetString());
        Assert.AreEqual(ArchiveMcpSession.LegacyVersion, initialized.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.AreEqual("archive_chats", listed.RootElement.GetProperty("result").GetProperty("tools")[0].GetProperty("name").GetString());
    }

    private static async Task<JsonElement> CallArchiveMcpAsync(ArchiveMcpSession server, string credential, string name, object arguments)
    {
        string request = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call",
            @params = new { _meta = new Dictionary<string, string> { ["io.modelcontextprotocol/protocolVersion"] = ArchiveMcpSession.ModernVersion }, name, arguments },
        });
        using var input = new StringReader(request + "\n");
        using var output = new StringWriter();
        await server.ServeAsync(input, output, credential, CancellationToken.None);
        using var response = JsonDocument.Parse(output.ToString());
        var result = response.RootElement.GetProperty("result");
        Assert.AreEqual(ArchiveMcpSession.ModernVersion, result.GetProperty("_meta").GetProperty("televault/protocolVersion").GetString());
        using var body = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        return body.RootElement.Clone();
    }
}
