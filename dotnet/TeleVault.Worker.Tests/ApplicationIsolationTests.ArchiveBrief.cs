using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public async Task McpBriefReturnsCitedCorrectionAndDiscoveryOnlyForTheNamedGrants()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var connections = new ArchiveConnections(fixture.Metadata);
        var (community, communityChat) = fixture.Seed(WorkspaceA, 105, "Community");
        var (personal, personalChat) = fixture.Seed(WorkspaceA, 106, "Personal");
        var projectsGrant = connections.Create(owner, "Projects", [new(fixture.First.Scope.AccountId, fixture.FirstChat)]);
        var communityGrant = connections.Create(owner, "Community", [new(community.Scope.AccountId, communityChat)]);
        var personalGrant = connections.Create(owner, "Personal", [new(personal.Scope.AccountId, personalChat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures([
            new MessageObservation(peer, 18, new(0, 3), [12], new PresentMessage("Event deadline May 14", [], SentAt: 1_900_000_000)),
            new MessageObservation(peer, 18, new(0, 4), [13], new PresentMessage("Corrected event deadline May 12", [],
                SentAt: 1_900_000_000, EditedAt: 1_900_002_000)),
        ]);
        fixture.CommitFixtures([
            new MessageObservation(peer, 18, new(0, 3), [22], new PresentMessage("Forwarded reminder: event deadline May 12", [])),
            new MessageObservation(peer, 19, new(0, 4), [23], new PresentMessage("New guide: register a borrowed telescope", [])),
        ], community);
        fixture.CommitFixtures([
            new MessageObservation(peer, 18, new(0, 3), [32], new PresentMessage("Unmentioned stargazing marker", [])),
        ], personal);

        var projects = await CallArchiveMcpAsync(server, projectsGrant.Credential, "archive_brief_evidence", new { connection = "Projects" });
        var group = await CallArchiveMcpAsync(server, communityGrant.Credential, "archive_brief_evidence", new { connection = "Community" });
        Assert.AreEqual("Projects", projects.GetProperty("connection").GetString());
        Assert.AreEqual("Community", group.GetProperty("connection").GetString());
        var correction = projects.GetProperty("evidence").GetProperty("messages").EnumerateArray().Single(item =>
            item.GetProperty("message").GetProperty("text").GetString() == "Corrected event deadline May 12");
        Assert.AreEqual("1900002000", correction.GetProperty("message").GetProperty("editedAt").GetString());
        StringAssert.Contains(correction.GetProperty("citation").GetString(), "/message-links/");
        Assert.IsFalse(projects.GetRawText().Contains("Event deadline May 14", StringComparison.Ordinal));
        StringAssert.Contains(group.GetRawText(), "Forwarded reminder: event deadline May 12");
        var guide = group.GetProperty("evidence").GetProperty("messages").EnumerateArray().Single(item =>
            item.GetProperty("message").GetProperty("text").GetString() == "New guide: register a borrowed telescope");
        StringAssert.Contains(guide.GetProperty("citation").GetString(), "/message-links/");
        Assert.IsFalse(projects.GetRawText().Contains("Unmentioned stargazing marker", StringComparison.Ordinal));
        Assert.IsFalse(group.GetRawText().Contains("Unmentioned stargazing marker", StringComparison.Ordinal));

        var ambiguous = await CallArchiveMcpAsync(server, projectsGrant.Credential, "archive_brief_evidence", new { });
        Assert.AreEqual("invalid_tool_arguments", ambiguous.GetProperty("error").GetString());
        var wrongTool = await CallArchiveMcpAsync(server, personalGrant.Credential, "archive_brief_evidence", new { connection = "Community" });
        Assert.AreEqual("connection_mismatch", wrongTool.GetProperty("error").GetString());
        var wrongContext = await CallArchiveMcpAsync(server, personalGrant.Credential, "archive_history",
            new { connection = "Community", account = personal.Scope.AccountId, chat = personalChat });
        Assert.AreEqual("connection_mismatch", wrongContext.GetProperty("error").GetString());
        connections.Update(owner, communityGrant.Connection.Id, 0, "Community", false, []);
        var revoked = await CallArchiveMcpAsync(server, communityGrant.Credential, "archive_brief_evidence", new { connection = "Community" });
        Assert.AreEqual("connection_unavailable", revoked.GetProperty("error").GetString());
    }
}
