using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

public sealed partial class ApplicationIsolationTests
{
    [TestMethod]
    public void GroupProfileProgressSeparatesCompletedBackfillFromLimitedRosterCoverage()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var owner = PrincipalFixture.Local(WorkspaceA);
        var scope = fixture.First.Scope;
        ReaderGroupProfileProgress Read() => fixture.Reader.GroupProfileProgress(owner, scope, fixture.FirstChat);

        Assert.AreEqual(new ReaderGroupProfileProgress(0, true, null, null, new(ArchiveJobStatus.Ready, 0)), Read());
        var claim = archive.TryClaimTelegramHistory(fixture.First)!;
        Assert.IsTrue(claim.Backfill);
        Assert.AreEqual(ArchiveJobStatus.Running, Read().Backfill?.Status);

        var author = new TelegramPeer(TelegramPeerKind.User, 31);
        var older = new MessageObservation(claim.Request.Peer, 16, null, [1],
            new PresentMessage("Earlier synthetic message", [], Sender: author), new("Synthetic author", null));
        var roster = new GroupRosterObservation(claim.Request.Peer, GroupRosterCoverage.Partial,
            [new(31, new("Synthetic author", null)), new(32, new("Synthetic member", null))]);
        Assert.IsTrue(archive.TryCommitTelegramHistory(claim, new(claim.Request, 16, 16, [older], Roster: roster)));
        var observed = new ReaderGroupProfileProgress(2, true, GroupRosterCoverage.Partial, fixture.DashboardTime.ToUnixTimeSeconds(),
            new(ArchiveJobStatus.Ready, 1));
        Assert.AreEqual(observed, Read());

        var final = archive.TryClaimTelegramHistory(fixture.First)!;
        Assert.IsTrue(archive.TryCommitTelegramHistory(final, new(final.Request, 0, 16, [])));
        Assert.AreEqual(observed with { Backfill = new(ArchiveJobStatus.Complete, 1) }, Read());
        Assert.AreEqual(0, fixture.Reader.GroupProfileProgress(PrincipalFixture.Local(WorkspaceB), fixture.Second.Scope,
            fixture.SecondChat).CapturedProfiles);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.GroupProfileProgress(owner,
            fixture.Second.Scope, fixture.SecondChat));
    }

    [TestMethod]
    public void GroupProfileHistoryRecordsDistinctTimedObservationsWithoutOverwritingMembership()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var group = new TelegramPeer(TelegramPeerKind.Group, 99);
        var author = new TelegramPeer(TelegramPeerKind.User, 32);
        long time = fixture.DashboardTime.ToUnixTimeSeconds();
        var message = new MessageObservation(group, 13, new SourceTransition(0, 13), [1],
            new PresentMessage("Synthetic group message", [], Sender: author), new("Before", "before"));
        var joined = new GroupMembershipObservation(group, author.Id, GroupMembership.Current, time - 15);
        var removed = joined with { Membership = GroupMembership.Former, SourceAt = time - 10 };
        var newer = message with { SenderProfile = new("After", null) };

        Assert.AreEqual(CaptureCommit.Committed,
            archive.CommitLive(new(fixture.First, 1, Guid.NewGuid(), null, [message, joined, newer, removed, removed, joined])));
        var owner = PrincipalFixture.Local(WorkspaceA);
        var page = fixture.Reader.GroupProfileHistory(owner, fixture.First.Scope, fixture.FirstChat, author.Id, null);
        Assert.HasCount(4, page.Changes);
        CollectionAssert.AreEqual(new[] { "After", "Before" }, page.Changes.Where(row => row.Membership is null).Select(row => row.Name).ToArray());
        Assert.AreEqual("before", page.Changes.Single(row => row.Name == "After").Username);
        var departure = page.Changes.Single(row => row.Membership == GroupMembership.Former);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(time - 10), departure.SourceAt);
        Assert.AreEqual(fixture.DashboardTime, departure.ObservedAt);
        Assert.AreEqual(GroupProfileEvidence.MembershipEvent, departure.Evidence);
        Assert.AreEqual(GroupMembership.Former,
            fixture.Reader.GroupProfiles(owner, fixture.First.Scope, fixture.FirstChat, null).Profiles.Single().Membership);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.GroupProfileHistory(PrincipalFixture.Local(WorkspaceB),
            fixture.Second.Scope, fixture.SecondChat, author.Id, null));
    }

    [TestMethod]
    public void GroupRosterKeepsOmittedProfilesAndShowsUnknownUntilThereIsCompleteEvidence()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var group = new TelegramPeer(TelegramPeerKind.Group, 99);
        var first = new GroupRosterMember(31, new("Message and roster", "both"));
        var second = new GroupRosterMember(32, new("Roster only", null));
        var message = new MessageObservation(group, 13, new SourceTransition(0, 13), [1],
            new PresentMessage("Synthetic group message", [], Sender: new(TelegramPeerKind.User, first.User)));
        Assert.AreEqual(CaptureCommit.Committed,
            archive.CommitLive(new(fixture.First, 1, Guid.NewGuid(), null, [message])));
        var claim = archive.TryClaimTelegramHistory(fixture.First)!;
        Assert.IsTrue(archive.TryCommitTelegramHistory(claim, new(claim.Request, 0, 0, [],
            Roster: new(group, GroupRosterCoverage.Complete, [first, second], Version: 7))));
        ReaderGroupProfiles Profiles() => fixture.Reader.GroupProfiles(PrincipalFixture.Local(WorkspaceA),
            fixture.First.Scope, fixture.FirstChat, null);
        var complete = Profiles();
        Assert.AreEqual(GroupRosterCoverage.Complete, complete.Coverage);
        Assert.IsTrue(complete.Profiles[0].SeenInMessages);
        Assert.IsTrue(complete.Profiles[0].SeenInMembership);
        Assert.IsFalse(complete.Profiles[1].SeenInMessages);
        Assert.AreEqual(GroupMembership.Current, complete.Profiles[1].Membership);

        var partial = new GroupRosterObservation(group, GroupRosterCoverage.Partial, [first], Version: 8);
        Assert.AreEqual(CaptureCommit.Committed,
            archive.CommitLive(new(fixture.First, 2, Guid.NewGuid(), null, [partial, partial])));
        var uncertain = Profiles();
        Assert.AreEqual(GroupRosterCoverage.Partial, uncertain.Coverage);
        Assert.HasCount(2, uncertain.Profiles);
        Assert.AreEqual(GroupMembership.Unknown, uncertain.Profiles[1].Membership);
        Assert.AreEqual(GroupMembership.Current, uncertain.Profiles[1].LastKnownMembership);

        Assert.AreEqual(CaptureCommit.Committed,
            archive.CommitLive(new(fixture.First, 3, Guid.NewGuid(), null,
                [partial with { Coverage = GroupRosterCoverage.Complete, Version = 9 }])));
        Assert.AreEqual(GroupMembership.Former, Profiles().Profiles[1].Membership);
    }

    [TestMethod]
    public void GroupRosterNormalizesVisibleBasicAndSupergroupPeople()
    {
        var group = new TelegramPeer(TelegramPeerKind.Group, 99);
        var profiles = new Dictionary<long, User> { [31] = new User { id = 31, first_name = "Synthetic" } };
        var basic = WTelegramAccountClient.BasicGroupRoster(group, new ChatParticipants
        {
            chat_id = 99, version = 3, participants = [new ChatParticipant { user_id = 31 }],
        }, profiles);
        Assert.AreEqual(GroupRosterCoverage.Complete, basic.Coverage);
        Assert.AreEqual("Synthetic", basic.Members.Single().Profile?.Name);
        var supergroup = WTelegramAccountClient.VisibleSupergroupMembers(
            [new ChannelParticipant { user_id = 31 }, new ChannelParticipantAdmin { user_id = 32 },
                new ChannelParticipantLeft { peer = new PeerUser { user_id = 33 } }], profiles).ToArray();
        CollectionAssert.AreEqual(new long[] { 31, 32 }, supergroup.Select(member => member.User).ToArray());
        Assert.IsNull(supergroup[1].Profile);
    }

    [TestMethod]
    public void GroupMessageProfilesStayLinkedAndScoped()
    {
        using var fixture = new ArchiveFixture();
        var archive = fixture.Metadata;
        var group = new TelegramPeer(TelegramPeerKind.Group, 99);
        var sender = new TelegramPeer(TelegramPeerKind.User, 9007199254740993);
        var message = new MessageObservation(group, 13, new SourceTransition(0, 13), [1],
            new PresentMessage("Synthetic group message", [], Sender: sender),
            new CapturedGroupProfile("First profile", "synthetic", Bio: "Visible group bio"));
        Assert.AreEqual(CaptureCommit.Committed,
            archive.CommitLive(new(fixture.First, 1, Guid.NewGuid(), null, [message, message])));
        Assert.AreEqual(CaptureCommit.Committed,
            archive.CommitLive(new(fixture.Second, 1, Guid.NewGuid(), null, [message with
            {
                SenderProfile = new CapturedGroupProfile("Second profile", null),
            }])));

        var first = fixture.Reader.GroupProfiles(PrincipalFixture.Local(WorkspaceA), fixture.First.Scope, fixture.FirstChat, null)
            .Profiles.Single();
        Assert.AreEqual("9007199254740993", first.TelegramId);
        Assert.AreEqual("First profile", first.Name);
        Assert.AreEqual("synthetic", first.Username);
        Assert.AreEqual("Visible group bio", first.Bio);
        Assert.IsTrue(first.SeenInMessages);
        Assert.AreEqual("Second profile", fixture.Reader.GroupProfiles(PrincipalFixture.Local(WorkspaceB),
            fixture.Second.Scope, fixture.SecondChat, null).Profiles.Single().Name);
        Assert.ThrowsExactly<KeyNotFoundException>(() => fixture.Reader.GroupProfiles(PrincipalFixture.Local(WorkspaceA),
            fixture.First.Scope, long.MaxValue, null));

        var deselected = fixture.SetFixtureChatSelection(false);
        Assert.AreEqual(CaptureCommit.Committed, archive.CommitLive(new(deselected, 2, Guid.NewGuid(), null,
            [message with { SenderProfile = new CapturedGroupProfile("Outside policy", null) }])));
        Assert.AreEqual("First profile", fixture.Reader.GroupProfiles(PrincipalFixture.Local(WorkspaceA),
            fixture.First.Scope, fixture.FirstChat, null).Profiles.Single().Name);
    }
}
