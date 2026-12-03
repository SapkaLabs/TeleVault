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
            new MessageObservation(peer, 18, new(0, 4), [13], new PresentMessage("Event deadline May 12", [],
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
            item.GetProperty("message").GetProperty("text").GetString() == "Event deadline May 12");
        Assert.AreEqual("1900002000", correction.GetProperty("message").GetProperty("editedAt").GetString());
        StringAssert.Contains(correction.GetProperty("citation").GetString(), "/message-links/");
        Assert.IsFalse(projects.GetRawText().Contains("Event deadline May 14", StringComparison.Ordinal));
        var revisions = await CallArchiveMcpAsync(server, projectsGrant.Credential, "archive_message_revisions",
            new { connection = "Projects", account = fixture.First.Scope.AccountId, chat = fixture.FirstChat, message = 18 });
        var retained = revisions.GetProperty("evidence");
        var versions = retained.GetProperty("revisions").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { "Event deadline May 14", "Event deadline May 12" },
            versions.Select(item => item.GetProperty("text").GetString()).ToArray());
        Assert.AreEqual(versions[^1].GetProperty("observation").GetString(), retained.GetProperty("currentObservation").GetString());
        Assert.AreEqual(correction.GetProperty("citation").GetString(), retained.GetProperty("citation").GetString());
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

    [TestMethod]
    public async Task McpBriefPagesOnlyItsScopedObservationsAndRejectsForeignOrStaleCursors()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var other = PrincipalFixture.Local(WorkspaceB);
        long account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        Assert.AreEqual(account, fixture.Second.Scope.AccountId);
        Assert.AreEqual(chat, fixture.SecondChat);
        var connections = new ArchiveConnections(fixture.Metadata);
        var projects = connections.Create(owner, "Projects", [new(account, chat)]);
        var foreign = connections.Create(other, "Projects", [new(account, chat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        var hidden = new TelegramPeer(TelegramPeerKind.Group, 444);
        Assert.IsTrue(fixture.Metadata.TryPublishTelegramDiscovery(fixture.First, [new(hidden, "Excluded chat")]));
        var catalog = fixture.Metadata.ReadTelegramCatalog(fixture.First.Scope, 0, "Excluded");
        long hiddenChat = catalog.Chats.Single().Id;
        Assert.IsNotNull(fixture.Metadata.TrySetTelegramSelection(fixture.First.Scope, catalog.Revisions.Desired, [new(hiddenChat, true)]));
        var authority = fixture.Metadata.ReadTelegramLivePlan(fixture.First.Scope)!.Authority;
        fixture.CommitFixtures([
            new MessageObservation(hidden, 17, new(0, 3), [2], new PresentMessage("Excluded workspace A evidence", [])),
            .. Enumerable.Range(18, 30).Select(id => new MessageObservation(peer, id, new(0, id - 14), [(byte)id],
                new PresentMessage($"Visible workspace A evidence {id}", []))),
            new MessageObservation(peer, 17, null, [200], new PresentMessage("Disputed timing for the older message", [])),
        ], authority);

        var first = await CallArchiveMcpAsync(server, projects.Credential, "archive_brief_evidence", new { connection = "Projects" });
        string cursor = first.GetProperty("evidence").GetProperty("next").GetString()!;
        fixture.CommitFixtures([
            new MessageObservation(peer, 18, new(0, 34), [201], new PresentMessage("New observation after page one", [])),
        ], authority, previousReceipt: 2);
        var second = await CallArchiveMcpAsync(server, projects.Credential, "archive_brief_evidence", new { connection = "Projects", cursor });
        var ids = first.GetProperty("evidence").GetProperty("messages").EnumerateArray()
            .Concat(second.GetProperty("evidence").GetProperty("messages").EnumerateArray())
            .Select(item => item.GetProperty("message").GetProperty("message").GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "17" }.Concat(Enumerable.Range(18, 30).Reverse()
            .Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray(), ids);
        var dispute = first.GetProperty("evidence").GetProperty("messages")[0].GetProperty("message");
        Assert.IsTrue(dispute.GetProperty("hasUnresolvedRevision").GetBoolean());
        Assert.AreEqual("pebble from A", dispute.GetProperty("text").GetString());
        var changed = await CallArchiveMcpAsync(server, projects.Credential, "archive_message_revisions", new
        {
            connection = "Projects", account, chat, message = 17, observation = dispute.GetProperty("activityObservation").GetString(),
        });
        var disputedRevision = changed.GetProperty("evidence").GetProperty("revisions").EnumerateArray()
            .Single(revision => revision.GetProperty("resolution").GetString() == "unresolved");
        Assert.AreEqual("Disputed timing for the older message", disputedRevision.GetProperty("text").GetString());
        Assert.IsFalse(second.GetProperty("evidence").TryGetProperty("next", out _));
        Assert.IsFalse(first.GetRawText().Contains("Excluded workspace A evidence", StringComparison.Ordinal));
        Assert.IsFalse(second.GetRawText().Contains("Excluded workspace A evidence", StringComparison.Ordinal));
        Assert.IsFalse(first.GetRawText().Contains("pebble from B", StringComparison.Ordinal));
        Assert.IsFalse(second.GetRawText().Contains("pebble from B", StringComparison.Ordinal));
        StringAssert.Contains(second.GetRawText(), "Visible workspace A evidence 18");
        Assert.IsFalse(second.GetRawText().Contains("New observation after page one", StringComparison.Ordinal));
        var fresh = await CallArchiveMcpAsync(server, projects.Credential, "archive_brief_evidence", new { connection = "Projects" });
        StringAssert.Contains(fresh.GetRawText(), "New observation after page one");
        var otherPage = await CallArchiveMcpAsync(server, foreign.Credential, "archive_brief_evidence", new { connection = "Projects" });
        StringAssert.Contains(otherPage.GetRawText(), "pebble from B");
        var cross = await CallArchiveMcpAsync(server, foreign.Credential, "archive_brief_evidence", new { connection = "Projects", cursor });
        Assert.AreEqual("invalid_tool_arguments", cross.GetProperty("error").GetString());

        connections.Update(owner, projects.Connection.Id, 0, "Projects", true, [new(account, hiddenChat)]);
        var stale = await CallArchiveMcpAsync(server, projects.Credential, "archive_brief_evidence", new { connection = "Projects", cursor });
        Assert.AreEqual("invalid_tool_arguments", stale.GetProperty("error").GetString());
        var denied = await CallArchiveMcpAsync(server, projects.Credential, "archive_message_revisions",
            new { connection = "Projects", account, chat, message = 17 });
        Assert.AreEqual("target_unavailable", denied.GetProperty("error").GetString());
    }
}
