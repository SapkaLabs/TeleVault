using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Application;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public async Task ExplicitTopicRemembersTheDeliveredAnswerAcrossArchiveRestart()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var connections = new ArchiveConnections(fixture.Metadata);
        long account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        var named = connections.Create(owner, "Projects", [new(account, chat)]);
        var topics = new ArchiveTopics(fixture.Metadata);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin, topics);

        var history = await CallArchiveMcpAsync(server, named.Credential, "archive_history", new { account, chat });
        long observation = long.Parse(history.GetProperty("evidence").GetProperty("messages")[0].GetProperty("observation").GetString()!);
        Assert.IsEmpty(topics.List(owner));
        var topic = topics.Create(owner, "Workshop", [named.Connection.Id]);
        var otherTopic = topics.Create(owner, "Garden", [named.Connection.Id]);
        var initial = await Resume(server, named, topic.Id);
        var initialDelivery = new TopicDeliveryInput(Checkpoint(initial),
            [new("The workshop is at North Hall.", [new(account, chat, Message, observation)])]);
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [initialDelivery]);

        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures([new MessageObservation(peer, (int)Message, new(0, 3), [2],
            new PresentMessage("Correction: South Hall", [], SentAt: 10, EditedAt: 20))]);
        var claim = fixture.Metadata.TryClaimTelegramHistory(fixture.First)!;
        Assert.IsTrue(claim.Backfill);
        var older = new MessageObservation(peer, 16, null, [1], new PresentMessage("Earlier directions", [], SentAt: 5));
        Assert.IsTrue(fixture.Metadata.TryCommitTelegramHistory(claim, new(claim.Request, 16, 17, [older])));
        fixture.Metadata.MarkTelegramCaptureInterrupted(fixture.First);

        var reopened = fixture.ReopenArchive();
        topics = new ArchiveTopics(reopened);
        server = new ArchiveMcpSession(new(reopened), new(new(reopened, null!, "1.0.0", fixture.Root), reopened),
            () => McpFixtureOrigin, topics);
        var compared = await Resume(server, named, topic.Id);
        Assert.AreEqual("The workshop is at North Hall.", compared.GetProperty("priorClaims")[0].GetProperty("text").GetString());
        Assert.AreEqual("known_account_capture_gap", compared.GetProperty("coverage").GetString());
        var changes = compared.GetProperty("observations").EnumerateArray().ToArray();
        Assert.HasCount(2, changes);
        Assert.AreEqual("Correction: South Hall", changes[0].GetProperty("text").GetString());
        Assert.IsTrue(changes[0].GetProperty("previouslyObserved").GetBoolean());
        Assert.AreEqual("16", changes[1].GetProperty("message").GetString());
        Assert.AreEqual("backfill", changes[1].GetProperty("provenance").GetString());
        Assert.AreEqual("no_delivered_answer", (await Resume(server, named, otherTopic.Id)).GetProperty("comparison").GetString());

        // Reading and abandoning a prepared answer preserves the previous comparison point.
        var retried = await Resume(server, named, topic.Id);
        Assert.HasCount(2, retried.GetProperty("observations").EnumerateArray().ToArray());
        var revision = long.Parse(changes[0].GetProperty("observation").GetString()!);
        var delivery = new TopicDeliveryInput(Checkpoint(retried),
            [new("The workshop moved to South Hall.", [new(account, chat, Message, revision)])]);
        var confirmation = Guid.NewGuid();
        topics.RecordDelivered(owner, topic.Id, confirmation, [delivery]);
        topics.RecordDelivered(owner, topic.Id, confirmation, [delivery]);
        Assert.ThrowsExactly<ArchiveTopicConflictException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [delivery]));
        var updated = await Resume(server, named, topic.Id);
        Assert.HasCount(0, updated.GetProperty("observations").EnumerateArray().ToArray());
        Assert.AreEqual("The workshop moved to South Hall.", updated.GetProperty("priorClaims")[0].GetProperty("text").GetString());

        topics.Forget(owner, topic.Id);
        Assert.AreEqual("target_unavailable", (await CallArchiveMcpAsync(server, named.Credential, "archive_topic_resume", new { topic = topic.Id }))
            .GetProperty("error").GetString());
        Assert.AreEqual(otherTopic.Id, topics.List(owner).Single().Id);
    }

    [TestMethod]
    public async Task TrackedTopicWithholdsOtherSourcesAndClaimsWithWithdrawnSupport()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var owner = PrincipalFixture.Local(WorkspaceA);
        long account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        var otherPeer = new TelegramPeer(TelegramPeerKind.Group, 444);
        Assert.IsTrue(archive.TryPublishTelegramDiscovery(fixture.First, [new(otherPeer, "Synthetic community")]));
        var catalog = archive.ReadTelegramCatalog(fixture.First.Scope, 0, "Synthetic community");
        long otherChat = catalog.Chats.Single().Id;
        Assert.IsNotNull(archive.TrySetTelegramSelection(fixture.First.Scope, catalog.Revisions.Desired, [new(otherChat, true)]));
        var selected = archive.ReadTelegramLivePlan(fixture.First.Scope)!.Authority;
        fixture.CommitFixtures([new MessageObservation(otherPeer, 19, new(0, 3), [2],
            new PresentMessage("Synthetic community notes", []))], selected);

        var connections = new ArchiveConnections(archive);
        var topics = new ArchiveTopics(archive);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, archive), () => McpFixtureOrigin, topics);
        var projects = connections.Create(owner, "Projects", [new(account, chat), new(account, otherChat)]);
        var community = connections.Create(owner, "Community", [new(account, otherChat)]);
        var topic = topics.Create(owner, "Workshop", [projects.Connection.Id, community.Connection.Id]);
        var first = await EvidenceFor(projects, chat);
        var second = await EvidenceFor(community, otherChat);
        var projectsRead = await Resume(server, projects, topic.Id);
        var communityRead = await Resume(server, community, topic.Id);
        var firstAnswer = new TopicDeliveryInput(Checkpoint(projectsRead),
            [new("Projects confirmed the date.", [first]), new("Both groups agree about the date.", [first, second])]);
        var foreignEvidence = new TopicDeliveryInput(Checkpoint(communityRead), [new("Unsupported", [first])]);
        var wrongRevision = new TopicDeliveryInput(Checkpoint(communityRead), [new("Missing attachment", [second with { MediaRevision = 999 }])]);
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [firstAnswer, foreignEvidence]));
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [firstAnswer, wrongRevision]));
        Assert.AreEqual("no_delivered_answer", (await Resume(server, projects, topic.Id)).GetProperty("comparison").GetString());
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [firstAnswer,
            new(Checkpoint(communityRead), [new("Community provided different directions.", [second])])]);

        var projectsResume = await Resume(server, projects, topic.Id);
        var communityResume = await Resume(server, community, topic.Id);
        Assert.HasCount(2, projectsResume.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("Community provided different directions.", projectsResume.GetRawText());
        Assert.HasCount(1, communityResume.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("Projects confirmed the date.", communityResume.GetRawText());
        Assert.DoesNotContain("Both groups agree about the date.", communityResume.GetRawText());

        var otherOwner = AddTopicTestOwner(fixture);
        var outsiders = connections.Create(otherOwner, "Other Owner", [new(account, chat), new(account, otherChat)]);
        Assert.IsEmpty(topics.List(otherOwner));
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.Forget(otherOwner, topic.Id));
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.RecordDelivered(otherOwner, topic.Id, Guid.NewGuid(),
            [new(Checkpoint(projectsResume), [])]));
        Assert.AreEqual("target_unavailable", (await CallArchiveMcpAsync(server, outsiders.Credential,
            "archive_topic_resume", new { topic = topic.Id })).GetProperty("error").GetString());

        connections.Update(owner, projects.Connection.Id, projects.Connection.Revision, projects.Connection.Name, true, [new(account, chat)]);
        Assert.ThrowsExactly<ArchiveTopicConflictException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(),
            [new(Checkpoint(projectsResume), [])]));
        var withdrawn = await Resume(server, projects, topic.Id);
        Assert.IsTrue(withdrawn.GetProperty("scopeChanged").GetBoolean());
        Assert.IsTrue(withdrawn.GetProperty("priorEvidenceIncomplete").GetBoolean());
        Assert.IsTrue(withdrawn.GetProperty("needsFreshLookup").GetBoolean());
        Assert.AreEqual("Projects confirmed the date.", withdrawn.GetProperty("priorClaims")[0].GetProperty("text").GetString());
        Assert.HasCount(1, withdrawn.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("Both groups agree about the date.", withdrawn.GetRawText());
        Assert.AreEqual("Community provided different directions.", (await Resume(server, community, topic.Id))
            .GetProperty("priorClaims")[0].GetProperty("text").GetString());

        async Task<TopicEvidenceReference> EvidenceFor(CreatedArchiveConnection source, long target)
        {
            var history = await CallArchiveMcpAsync(server, source.Credential, "archive_history", new { account, chat = target });
            var row = history.GetProperty("evidence").GetProperty("messages")[0];
            return new(account, target, long.Parse(row.GetProperty("message").GetString()!),
                long.Parse(row.GetProperty("observation").GetString()!));
        }
    }

    [TestMethod]
    public async Task APartialTopicScanCannotAdvanceTheDeliveredPosition()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var topics = new ArchiveTopics(fixture.Metadata);
        var connections = new ArchiveConnections(fixture.Metadata);
        var source = connections.Create(owner, "Workshop", [new(fixture.First.Scope.AccountId, fixture.FirstChat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin, topics);
        var topic = topics.Create(owner, "Workshop", [source.Connection.Id]);
        var start = await Resume(server, source, topic.Id);
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(Checkpoint(start), [])]);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        MessageObservation Observe(int message) =>
            new(peer, message, new(0, message), [(byte)message], new PresentMessage("Synthetic update", [], SentAt: 5));
        fixture.CommitFixtures(Enumerable.Range(18, 17).Select(Observe).ToArray());
        var partial = await Resume(server, source, topic.Id);
        var next = partial.GetProperty("next").GetString()!;
        Assert.IsFalse(partial.TryGetProperty("checkpoint", out _));
        Assert.ThrowsExactly<ArgumentException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(next, [])]));

        fixture.CommitFixtures([Observe(35)], previousReceipt: 2);
        var last = await Resume(server, source, topic.Id, next);
        Assert.HasCount(1, last.GetProperty("observations").EnumerateArray().ToArray());
        Assert.AreEqual("34", last.GetProperty("observations")[0].GetProperty("message").GetString());
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(Checkpoint(last), [])]);
        var after = await Resume(server, source, topic.Id);
        Assert.HasCount(1, after.GetProperty("observations").EnumerateArray().ToArray());
        Assert.AreEqual("35", after.GetProperty("observations")[0].GetProperty("message").GetString());
    }

    private static TeleVault.Contracts.Principal AddTopicTestOwner(ArchiveFixture fixture)
    {
        const long user = 1000;
        using var connection = new SqliteConnection($"Data Source={Path.Combine(fixture.Root, "archive.sqlite3")};Pooling=False");
        connection.Open();
        using var seed = connection.CreateCommand();
        seed.CommandText = """
            INSERT INTO ApplicationUser (Id) VALUES ($user);
            INSERT INTO WorkspaceMembership (WorkspaceId, UserId, Active, Role, Revision) VALUES ($workspace, $user, 1, 1, 0);
            INSERT INTO TelegramAccountGrant (WorkspaceId, AccountId, UserId) VALUES ($workspace, $account, $user);
            """;
        seed.Parameters.AddWithValue("$workspace", WorkspaceA);
        seed.Parameters.AddWithValue("$user", user);
        seed.Parameters.AddWithValue("$account", fixture.First.Scope.AccountId);
        seed.ExecuteNonQuery();
        var access = new OwnerBrowserAccess(WorkspaceA, TimeProvider.System, fixture.Metadata.ReadWorkspaceAccess);
        return access.ResolvePrincipal(access.IssueGrant(user));
    }

    private static async Task<JsonElement> Resume(ArchiveMcpSession server, CreatedArchiveConnection connection, Guid topic,
        string? cursor = null)
    {
        object args = cursor is null ? new { topic } : new { topic, cursor };
        return (await CallArchiveMcpAsync(server, connection.Credential, "archive_topic_resume", args)).GetProperty("evidence");
    }

    private static string Checkpoint(JsonElement resume) => resume.GetProperty("checkpoint").GetString()!;
}
