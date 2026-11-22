using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class OwnerBrowserAccessTests
{
    [TestMethod]
    public void LaunchIsOneUseAndAnExpiredOrPreviouslyIssuedGrantCannotCommit()
    {
        var clock = new TestClock();
        var owner = new OwnerBrowserAccess(11, clock);
        var launch = owner.MintLaunchPath().Split('#');
        Assert.IsTrue(launch[0].StartsWith("/open/", StringComparison.Ordinal));
        Assert.AreEqual(64, launch[1].Length);
        string grantToken = owner.Exchange(launch[1]);
        Assert.AreNotEqual(launch[1], grantToken);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(launch[1]));
        var grant = owner.ResolvePrincipal(grantToken);
        Assert.AreEqual(11L, grant.Workspace);
        Assert.AreEqual(42, grant.Admit(() => 42));

        var oldLaunch = owner.MintLaunchPath().Split('#')[1];
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(oldLaunch));
        clock.Advance(TimeSpan.FromSeconds(43_140));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => grant.Admit(() => 0));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => new OwnerBrowserAccess(11, clock).ResolvePrincipal(grantToken));
    }

    [TestMethod]
    public void RevocationAndShutdownInvalidatePreviouslyAuthorizedHandles()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        string token = owner.Exchange(owner.MintLaunchPath().Split('#')[1]);
        var grant = owner.ResolvePrincipal(token);
        owner.Revoke(token);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => grant.Admit(() => true));

        var later = owner.ResolvePrincipal(owner.Exchange(owner.MintLaunchPath().Split('#')[1]));
        owner.Close();
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => later.Admit(() => true));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.MintLaunchPath());
    }

    [TestMethod]
    public void PendingBootstrapsAndLiveGrantsHaveIndependentCapacityLimits()
    {
        var clock = new TestClock();
        var owner = new OwnerBrowserAccess(1, clock);
        for (int i = 0; i < 32; i++)
            owner.MintLaunchPath();
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() => owner.MintLaunchPath());
        clock.Advance(TimeSpan.FromSeconds(60));
        var grants = new List<string>();
        for (int i = 0; i < 64; i++)
            grants.Add(owner.Exchange(owner.MintLaunchPath().Split('#')[1]));
        string blocked = owner.MintLaunchPath().Split('#')[1];
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() => owner.Exchange(blocked));
        owner.Revoke(grants[0]);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(blocked));
        Assert.AreEqual(64, owner.Exchange(owner.MintLaunchPath().Split('#')[1]).Length);
    }

    [TestMethod]
    public void EventStreamsShareTheGrantLimitAndAreSignaledOnRevocation()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        string token = owner.Exchange(owner.MintLaunchPath().Split('#')[1]);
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
        var principal = owner.ResolvePrincipal(owner.Exchange(owner.MintLaunchPath().Split('#')[1]));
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
