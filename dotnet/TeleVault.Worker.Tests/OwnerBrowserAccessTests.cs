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

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }
}
