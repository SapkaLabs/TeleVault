using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class OwnerBrowserAccessTests
{
    [TestMethod]
    public void GrantExpiresAfterTwelveHours()
    {
        var clock = new TestClock();
        var owner = new OwnerBrowserAccess(11, clock);
        var principal = owner.ResolvePrincipal(owner.IssueGrant());
        clock.Advance(TimeSpan.FromHours(12));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => principal.Admit(() => true));
    }

    [TestMethod]
    public void RevocationAndShutdownInvalidatePreviouslyAuthorizedHandles()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        string token = PrincipalFixture.Authorize(owner);
        var grant = owner.ResolvePrincipal(token);
        owner.Revoke(token);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => grant.Admit(() => true));

        var later = owner.ResolvePrincipal(PrincipalFixture.Authorize(owner));
        owner.Close();
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => later.Admit(() => true));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.IssueGrant());
    }

    [TestMethod]
    public void GrantCapacityIsReleasedOnRevocation()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        string first = owner.IssueGrant();
        for (int i = 1; i < 64; i++)
            owner.IssueGrant();
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() => owner.IssueGrant());
        owner.Revoke(first);
        Assert.HasCount(64, owner.IssueGrant());
    }

    [TestMethod]
    public void EventStreamsShareTheGrantLimitAndAreSignaledOnRevocation()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        string token = PrincipalFixture.Authorize(owner);
        using var first = owner.ResolvePrincipal(token).OpenStream();
        using var second = owner.ResolvePrincipal(token).OpenStream();
        using var third = owner.ResolvePrincipal(token).OpenStream();
        using var fourth = owner.ResolvePrincipal(token).OpenStream();
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() => owner.ResolvePrincipal(token).OpenStream());
        third.Dispose();
        using var replacement = owner.ResolvePrincipal(token).OpenStream();
        owner.Revoke(token);
        Assert.IsTrue(first.Revoked.IsCancellationRequested);
        Assert.IsTrue(replacement.Revoked.IsCancellationRequested);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.ResolvePrincipal(token));
    }

    [TestMethod]
    public void WorkspaceMembershipFencesRolesAccountsAndPreviouslyAdmittedStreams()
    {
        var access = new WorkspaceAccess(WorkspaceRole.Reader, 1, [11]);
        var owner = new OwnerBrowserAccess(1, new TestClock(), (_, _) => access);
        var principal = owner.ResolvePrincipal(PrincipalFixture.Authorize(owner));
        using var stream = principal.OpenStream();

        Assert.IsTrue(principal.Admit(() => true, 11, WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => principal.Admit(() => true, 12, WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => principal.Admit(() => true, 11, WorkspaceRole.Operator));

        access = access with { Revision = 2, Accounts = [] };
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => principal.Admit(() => true, 11, WorkspaceRole.Reader));
        Assert.IsTrue(stream.Revoked.IsCancellationRequested);
    }

    [TestMethod]
    public void AReadersMembershipAndRevocationAreIndependentOfTheLocalOwner()
    {
        const long workspace = 11;
        const long ownerId = 1;
        const long readerId = 2;
        var ownerMembership = new WorkspaceAccess(WorkspaceRole.Owner, 1, [101, 102]);
        WorkspaceAccess? readerMembership = new(WorkspaceRole.Reader, 1, [102]);
        var access = new OwnerBrowserAccess(workspace, new TestClock(), (id, user) =>
            id == workspace ? user switch { ownerId => ownerMembership, readerId => readerMembership, _ => null } : null);

        var owner = access.ResolvePrincipal(access.IssueGrant());
        var reader = access.ResolvePrincipal(access.IssueGrant(readerId));
        using var ownerStream = owner.OpenStream();
        using var readerStream = reader.OpenStream();
        Assert.AreEqual(ownerId, owner.ApplicationUser);
        Assert.AreEqual(readerId, reader.ApplicationUser);
        Assert.IsTrue(owner.Admit(() => true, 101, WorkspaceRole.Owner));
        Assert.IsTrue(reader.Admit(() => true, 102, WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Admit(() => true, 101, WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Admit(() => true, 102, WorkspaceRole.Operator));

        readerMembership = null;
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => reader.Admit(() => true));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => access.IssueGrant(readerId));
        Assert.IsTrue(readerStream.Revoked.IsCancellationRequested);
        Assert.IsFalse(ownerStream.Revoked.IsCancellationRequested);
        Assert.IsTrue(owner.Admit(() => true, 102, WorkspaceRole.Owner));
    }

    [TestMethod]
    public void SelectedChatAuthorityDoesNotAuthorizeItsEntireAccountOrAnIdenticalChatIdElsewhere()
    {
        var membership = new WorkspaceAccess(WorkspaceRole.Reader, 1, [102]) { Chats = [new(101, 7)] };
        var access = new OwnerBrowserAccess(11, new TestClock(), (_, _) => membership);
        var reader = access.ResolvePrincipal(access.IssueGrant(2));
        Assert.IsTrue(reader.Admit(() => true, ArchiveAccessTarget.Chat(101, 7), WorkspaceRole.Reader));
        Assert.IsTrue(reader.Admit(() => true, ArchiveAccessTarget.Chat(102, 8), WorkspaceRole.Reader));
        Assert.IsTrue(reader.Admit(() => true, ArchiveAccessTarget.VisibleAccount(101), WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Admit(() => true, 101, WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Admit(() => true, ArchiveAccessTarget.Chat(101, 8), WorkspaceRole.Reader));
        Assert.ThrowsExactly<KeyNotFoundException>(() => reader.Admit(() => true, ArchiveAccessTarget.Chat(103, 7), WorkspaceRole.Reader));

        using var stream = reader.OpenStream();
        membership = membership with { Revision = 2, Chats = [] };
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => reader.Admit(() => true, ArchiveAccessTarget.Chat(101, 7), WorkspaceRole.Reader));
        Assert.IsTrue(stream.Revoked.IsCancellationRequested);
    }

    [TestMethod]
    public void AVerifiedPasswordRevisionCannotMintAGrantAfterAnAccessChange()
    {
        var membership = new WorkspaceAccess(WorkspaceRole.Reader, 2, [102]);
        var access = new OwnerBrowserAccess(11, new TestClock(), (_, _) => membership);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => access.IssueGrant(2, verifiedReaderRevision: 1));
        Assert.AreEqual(2, access.ResolvePrincipal(access.IssueGrant(2, verifiedReaderRevision: 2)).ApplicationUser);
        membership = membership with { Role = WorkspaceRole.Owner };
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => access.IssueGrant(2, verifiedReaderRevision: 2));
    }

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }
}
