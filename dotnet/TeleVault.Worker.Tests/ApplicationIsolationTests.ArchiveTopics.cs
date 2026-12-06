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
        string token = connections.IssueToken(owner);
        long account = fixture.First.Scope.AccountId;
        long chat = fixture.FirstChat;
        var named = connections.Create(owner, "Projects", [new(account, chat)]);
        var topics = new ArchiveTopics(fixture.Metadata, connections);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin, topics);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        fixture.CommitFixtures([
            new MessageObservation(peer, (int)Message, new(0, 3), [2], new PresentMessage("The workshop is at North Hall.", [], SentAt: 10)),
            new MessageObservation(peer, 18, new(0, 4), [3], new PresentMessage("Bring a rake for the garden.", [], SentAt: 12)),
        ]);

        var history = await CallArchiveMcpAsync(server, token, "archive_history", new { sourceId = named.Id, account, chat });
        var messages = history.GetProperty("evidence").GetProperty("messages");
        long observation = long.Parse(messages[0].GetProperty("observation").GetString()!);
        long gardenObservation = long.Parse(messages[1].GetProperty("observation").GetString()!);
        Assert.IsEmpty(topics.List(owner));
        var topic = topics.Create(owner, "Workshop", [named.Id]);
        var otherTopic = topics.Create(owner, "Garden", [named.Id]);
        var initial = await Resume(server, token, named, topic.Id);
        Assert.HasCount(3, initial.GetProperty("observations").EnumerateArray().ToArray());
        var initialDelivery = new TopicDeliveryInput(Checkpoint(initial),
            [new("The workshop is at North Hall.", [new(account, chat, Message, observation)])]);
        var initialReceipt = Guid.NewGuid();
        topics.RecordDelivered(owner, topic.Id, initialReceipt, [initialDelivery]);
        var garden = await Resume(server, token, named, otherTopic.Id);
        var gardenDelivery = new TopicDeliveryInput(Checkpoint(garden),
            [new("Bring a rake for the garden.", [new(account, chat, 18, gardenObservation)])]);
        topics.RecordDelivered(owner, otherTopic.Id, null, [gardenDelivery]);

        fixture.CommitFixtures([new MessageObservation(peer, (int)Message, new(0, 5), [4],
            new PresentMessage("Correction: South Hall", [], SentAt: 10, EditedAt: 20))], previousReceipt: 2);
        var claim = fixture.Metadata.TryClaimTelegramHistory(fixture.First)!;
        Assert.IsTrue(claim.Backfill);
        var older = new MessageObservation(peer, 16, null, [1], new PresentMessage("Earlier directions", [], SentAt: 5));
        Assert.IsTrue(fixture.Metadata.TryCommitTelegramHistory(claim, new(claim.Request, 16, 17, [older])));
        fixture.Metadata.MarkTelegramCaptureInterrupted(fixture.First);

        var reopened = fixture.ReopenArchive();
        connections = new ArchiveConnections(reopened);
        topics = new ArchiveTopics(reopened, connections);
        topics.RecordDelivered(owner, topic.Id, initialReceipt, [initialDelivery]);
        topics.RecordDelivered(owner, otherTopic.Id, null, [gardenDelivery]);
        Assert.ThrowsExactly<ArchiveTopicConflictException>(() => topics.RecordDelivered(owner, topic.Id, initialReceipt,
            [initialDelivery with { Claims = [] }]));
        server = new ArchiveMcpSession(connections, new(new(reopened, null!, "1.0.0", fixture.Root), reopened),
            () => McpFixtureOrigin, topics);
        var compared = await Resume(server, token, named, topic.Id);
        Assert.AreEqual("The workshop is at North Hall.", compared.GetProperty("priorClaims")[0].GetProperty("text").GetString());
        Assert.AreEqual("known_account_capture_gap", compared.GetProperty("coverage").GetString());
        var changes = compared.GetProperty("observations").EnumerateArray().ToArray();
        Assert.HasCount(2, changes);
        Assert.AreEqual("Correction: South Hall", changes[0].GetProperty("text").GetString());
        Assert.IsTrue(changes[0].GetProperty("previouslyObserved").GetBoolean());
        Assert.AreEqual("16", changes[1].GetProperty("message").GetString());
        Assert.AreEqual("backfill", changes[1].GetProperty("provenance").GetString());
        var recalledGarden = await Resume(server, token, named, otherTopic.Id);
        Assert.AreEqual("Bring a rake for the garden.", recalledGarden.GetProperty("priorClaims")[0].GetProperty("text").GetString());

        // Reading and abandoning a prepared answer preserves the previous comparison point.
        var retried = await Resume(server, token, named, topic.Id);
        Assert.HasCount(2, retried.GetProperty("observations").EnumerateArray().ToArray());
        var revision = long.Parse(changes[0].GetProperty("observation").GetString()!);
        var delivery = new TopicDeliveryInput(Checkpoint(retried),
            [new("The workshop moved to South Hall.", [new(account, chat, Message, revision)])]);
        var confirmation = Guid.NewGuid();
        topics.RecordDelivered(owner, topic.Id, confirmation, [delivery]);
        topics.RecordDelivered(owner, topic.Id, confirmation, [delivery]);
        Assert.ThrowsExactly<ArchiveTopicConflictException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [delivery]));
        var updated = await Resume(server, token, named, topic.Id);
        Assert.HasCount(0, updated.GetProperty("observations").EnumerateArray().ToArray());
        Assert.AreEqual("The workshop moved to South Hall.", updated.GetProperty("priorClaims")[0].GetProperty("text").GetString());

        using var inFlight = connections.ReadSourceForDelivery(token, new(named.Id), (_, _, _) => "Prepared topic evidence", topic: new(topic.Id));
        inFlight.Admit();
        topics.Forget(owner, topic.Id);
        Assert.IsTrue(inFlight.Revoked.IsCancellationRequested);
        Assert.AreEqual("target_unavailable", (await CallArchiveMcpAsync(server, token, "archive_topic_resume", new { sourceId = named.Id, topic = topic.Id }))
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
        string token = connections.IssueToken(owner);
        var topics = new ArchiveTopics(archive, connections);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, archive), () => McpFixtureOrigin, topics);
        var projects = connections.Create(owner, "Projects", [new(account, chat), new(account, otherChat)]);
        var community = connections.Create(owner, "Community", [new(account, otherChat)]);
        var topic = topics.Create(owner, "Workshop", [projects.Id, community.Id]);
        var first = await EvidenceFor(projects, chat);
        var second = await EvidenceFor(community, otherChat);
        var projectsRead = await Resume(server, token, projects, topic.Id);
        var communityRead = await Resume(server, token, community, topic.Id);
        var firstAnswer = new TopicDeliveryInput(Checkpoint(projectsRead),
            [new("Projects confirmed the date.", [first]), new("Both groups agree about the date.", [first, second])]);
        var foreignEvidence = new TopicDeliveryInput(Checkpoint(communityRead), [new("Unsupported", [first])]);
        var wrongRevision = new TopicDeliveryInput(Checkpoint(communityRead), [new("Missing attachment", [second with { MediaRevision = 999 }])]);
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [firstAnswer, foreignEvidence]));
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [firstAnswer, wrongRevision]));
        Assert.AreEqual("no_delivered_answer", (await Resume(server, token, projects, topic.Id)).GetProperty("comparison").GetString());
        var confirmation = Guid.NewGuid();
        var secondAnswer = new TopicDeliveryInput(Checkpoint(communityRead), [new("Community provided different directions.", [second])]);
        topics.RecordDelivered(owner, topic.Id, confirmation, [firstAnswer]);
        Assert.ThrowsExactly<ArchiveTopicConflictException>(() => topics.RecordDelivered(owner, topic.Id, confirmation, [secondAnswer]));
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [secondAnswer]);

        var projectsResume = await Resume(server, token, projects, topic.Id);
        var communityResume = await Resume(server, token, community, topic.Id);
        var wrongSource = await CallArchiveMcpAsync(server, token, "archive_topic_resume",
            new { topic = topic.Id, sourceId = Guid.NewGuid() });
        Assert.AreEqual("target_unavailable", wrongSource.GetProperty("error").GetString());
        Assert.HasCount(2, projectsResume.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("Community provided different directions.", projectsResume.GetRawText());
        Assert.HasCount(1, communityResume.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("Projects confirmed the date.", communityResume.GetRawText());
        Assert.DoesNotContain("Both groups agree about the date.", communityResume.GetRawText());

        var otherOwner = AddTopicTestOwner(fixture);
        string outsiderToken = connections.IssueToken(otherOwner);
        var outsiders = connections.Create(otherOwner, "Other Owner", [new(account, chat), new(account, otherChat)]);
        Assert.IsEmpty(topics.List(otherOwner));
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.Forget(otherOwner, topic.Id));
        Assert.ThrowsExactly<KeyNotFoundException>(() => topics.RecordDelivered(otherOwner, topic.Id, Guid.NewGuid(),
            [new(Checkpoint(projectsResume), [])]));
        Assert.AreEqual("target_unavailable", (await CallArchiveMcpAsync(server, outsiderToken,
            "archive_topic_resume", new { sourceId = outsiders.Id, topic = topic.Id })).GetProperty("error").GetString());
        var foreignOwner = PrincipalFixture.Local(WorkspaceB);
        string foreignToken = connections.IssueToken(foreignOwner);
        var foreign = connections.Create(foreignOwner, "Projects", [new(fixture.Second.Scope.AccountId, fixture.SecondChat)]);
        var foreignResult = await CallArchiveMcpAsync(server, foreignToken, "archive_topic_resume", new { sourceId = foreign.Id, topic = topic.Id });
        var missingResult = await CallArchiveMcpAsync(server, foreignToken, "archive_topic_resume", new { sourceId = foreign.Id, topic = Guid.NewGuid() });
        Assert.AreEqual(missingResult.GetProperty("error").GetString(), foreignResult.GetProperty("error").GetString());
        Assert.AreEqual("target_unavailable", foreignResult.GetProperty("error").GetString());

        connections.Update(owner, projects.Id, projects.Revision, projects.Name, [new(account, chat)]);
        Assert.ThrowsExactly<ArchiveTopicConflictException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(),
            [new(Checkpoint(projectsResume), [])]));
        var withdrawn = await Resume(server, token, projects, topic.Id);
        Assert.IsTrue(withdrawn.GetProperty("scopeChanged").GetBoolean());
        Assert.IsTrue(withdrawn.GetProperty("priorEvidenceIncomplete").GetBoolean());
        Assert.IsTrue(withdrawn.GetProperty("needsFreshLookup").GetBoolean());
        Assert.AreEqual("Projects confirmed the date.", withdrawn.GetProperty("priorClaims")[0].GetProperty("text").GetString());
        Assert.HasCount(1, withdrawn.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("Both groups agree about the date.", withdrawn.GetRawText());
        Assert.AreEqual("Community provided different directions.", (await Resume(server, token, community, topic.Id))
            .GetProperty("priorClaims")[0].GetProperty("text").GetString());

        async Task<TopicEvidenceReference> EvidenceFor(ArchiveSource source, long target)
        {
            var history = await CallArchiveMcpAsync(server, token, "archive_history", new { sourceId = source.Id, account, chat = target });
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
        var connections = new ArchiveConnections(fixture.Metadata);
        string token = connections.IssueToken(owner);
        var topics = new ArchiveTopics(fixture.Metadata, connections);
        var source = connections.Create(owner, "Workshop", [new(fixture.First.Scope.AccountId, fixture.FirstChat)]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin, topics);
        var topic = topics.Create(owner, "Workshop", [source.Id]);
        var start = await Resume(server, token, source, topic.Id);
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(Checkpoint(start), [])]);
        var peer = new TelegramPeer(TelegramPeerKind.Group, 99);
        MessageObservation Observe(int message) =>
            new(peer, message, new(0, message), [(byte)message], new PresentMessage("Synthetic update", [], SentAt: 5));
        fixture.CommitFixtures(Enumerable.Range(18, 17).Select(Observe).ToArray());
        var partial = await Resume(server, token, source, topic.Id);
        var next = partial.GetProperty("next").GetString()!;
        Assert.IsFalse(partial.TryGetProperty("checkpoint", out _));
        Assert.ThrowsExactly<ArgumentException>(() => topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(next, [])]));

        fixture.CommitFixtures([Observe(35)], previousReceipt: 2);
        var last = await Resume(server, token, source, topic.Id, next);
        Assert.HasCount(1, last.GetProperty("observations").EnumerateArray().ToArray());
        Assert.AreEqual("34", last.GetProperty("observations")[0].GetProperty("message").GetString());
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(Checkpoint(last), [])]);
        var after = await Resume(server, token, source, topic.Id);
        Assert.HasCount(1, after.GetProperty("observations").EnumerateArray().ToArray());
        Assert.AreEqual("35", after.GetProperty("observations")[0].GetProperty("message").GetString());
    }

    [TestMethod]
    public async Task ConfirmedAccountErasureCancelsTopicReadsAndRemovesSavedClaims()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var connections = new ArchiveConnections(archive);
        string token = connections.IssueToken(owner);
        var topics = new ArchiveTopics(archive, connections);
        var scope = fixture.First.Scope;
        var source = connections.Create(owner, "Projects", [new(scope.AccountId, fixture.FirstChat)]);
        var topic = topics.Create(owner, "Topic", [source.Id]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, archive), () => McpFixtureOrigin, topics);
        var baseline = await Resume(server, token, source, topic.Id);
        var observation = long.Parse(baseline.GetProperty("observations")[0].GetProperty("observation").GetString()!);
        const string claim = "pebble from A";
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [
            new(Checkpoint(baseline), [new(claim, [new(scope.AccountId, fixture.FirstChat, Message, observation)])]),
        ]);
        var account = archive.ReadTelegramAccount(scope)!;
        var disconnected = archive.TrySaveTelegramAuthorization(account, account.Authorization with
        {
            Registration = null, Phase = new TelegramAccountPhase.Disconnected(),
        })!;
        using var active = connections.ReadSourceForDelivery(token, new(source.Id), (_, _, _) => "Prepared topic evidence", topic: new(topic.Id));
        active.Admit();
        using var exports = new PreparedChatExports(fixture.ExportWriter(), fixture.Root);
        var erasure = new ArchiveErasure(archive, null!, exports, connections);
        Assert.AreEqual(ArchiveErasureResult.Complete,
            erasure.Delete(owner, scope, disconnected.Authorization.Revision, disconnected.Name, CancellationToken.None));
        Assert.IsTrue(active.Revoked.IsCancellationRequested);

        var recalled = await Resume(server, token, source, topic.Id);
        Assert.IsTrue(recalled.GetProperty("priorEvidenceIncomplete").GetBoolean());
        Assert.HasCount(0, recalled.GetProperty("priorClaims").EnumerateArray().ToArray());
        using var database = new SqliteConnection($"Data Source={Path.Combine(fixture.Root, "archive.sqlite3")};Pooling=False");
        database.Open();
        using var read = database.CreateCommand();
        read.CommandText = "SELECT Delivered FROM ArchiveTopic";
        Assert.DoesNotContain(claim, (string)read.ExecuteScalar()!);
    }

    [TestMethod]
    public async Task TopicRecallRequiresTheExactStillGrantedAttachmentRevision()
    {
        using var fixture = new ArchiveFixture();
        var owner = PrincipalFixture.Local(WorkspaceA);
        var sample = fixture.CaptureOfflineExportFixture();
        var scope = fixture.First.Scope;
        var anchor = new ReaderAnchor(fixture.FirstChat, 19);
        var connections = new ArchiveConnections(fixture.Metadata);
        string token = connections.IssueToken(owner);
        var topics = new ArchiveTopics(fixture.Metadata, connections);
        var grant = connections.Create(owner, "Projects", [new(scope.AccountId, anchor.Chat)]);
        var topic = topics.Create(owner, "Recording", [grant.Id]);
        var server = new ArchiveMcpSession(connections, new(fixture.Reader, fixture.Metadata), () => McpFixtureOrigin, topics);
        var read = await CallArchiveMcpAsync(server, token, "archive_message_revisions", new
        {
            sourceId = grant.Id, account = scope.AccountId, chat = anchor.Chat, message = anchor.Message,
        });
        var revisions = read.GetProperty("evidence").GetProperty("revisions").EnumerateArray();
        string exactRevision = sample.Recording.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var known = revisions.Single(row => row.GetProperty("attachments").EnumerateArray().Any(attachment =>
            attachment.GetProperty("mediaRevision").GetString() == exactRevision));
        var reference = known.GetProperty("attachments").EnumerateArray().Single(attachment =>
            attachment.GetProperty("mediaRevision").GetString() == exactRevision);
        Assert.IsTrue(reference.GetProperty("hasRetainedOriginal").GetBoolean());
        long observation = long.Parse(known.GetProperty("observation").GetString()!);
        long mediaRevision = long.Parse(reference.GetProperty("mediaRevision").GetString()!);
        var baseline = await Resume(server, token, grant, topic.Id);
        topics.RecordDelivered(owner, topic.Id, Guid.NewGuid(), [new(Checkpoint(baseline),
            [new("The synthetic recording is available.", [new(scope.AccountId, anchor.Chat, anchor.Message, observation, mediaRevision)])])]);
        var recalled = await Resume(server, token, grant, topic.Id);
        Assert.AreEqual(sample.Recording.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            recalled.GetProperty("priorClaims")[0].GetProperty("evidence")[0].GetProperty("mediaRevision").GetString());

        connections.Update(owner, grant.Id, 0, grant.Name, []);
        var hidden = await Resume(server, token, grant, topic.Id);
        Assert.IsTrue(hidden.GetProperty("priorEvidenceIncomplete").GetBoolean());
        Assert.HasCount(0, hidden.GetProperty("priorClaims").EnumerateArray().ToArray());
        Assert.DoesNotContain("\"mediaRevision\"", hidden.GetRawText());
        var oldReference = await CallArchiveMcpAsync(server, token, "archive_message_revisions",
            new { sourceId = grant.Id, account = scope.AccountId, chat = anchor.Chat, message = anchor.Message, observation });
        Assert.AreEqual("target_unavailable", oldReference.GetProperty("error").GetString());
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

    private static async Task<JsonElement> Resume(ArchiveMcpSession server, string token, ArchiveSource source, Guid topic,
        string? cursor = null)
    {
        object args = cursor is null ? new { sourceId = source.Id, topic } : new { sourceId = source.Id, topic, cursor };
        return (await CallArchiveMcpAsync(server, token, "archive_topic_resume", args)).GetProperty("evidence");
    }

    private static string Checkpoint(JsonElement resume) => resume.GetProperty("checkpoint").GetString()!;
}
