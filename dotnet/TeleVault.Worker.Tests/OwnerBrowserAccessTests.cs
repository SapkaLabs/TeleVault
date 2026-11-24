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
        var launch = PrincipalFixture.Begin(owner);
        Assert.HasCount(32, launch.Navigation);
        Assert.IsNull(owner.Exchange(launch.Navigation, launch.Proof));
        Assert.IsTrue(owner.TryApprove(launch.Navigation, launch.Code));
        string grantToken = owner.Exchange(launch.Navigation, launch.Proof)!;
        Assert.AreNotEqual(launch.Proof, grantToken);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(launch.Navigation, launch.Proof));
        var grant = owner.ResolvePrincipal(grantToken);
        Assert.AreEqual(11L, grant.Workspace);
        Assert.AreEqual(42, grant.Admit(() => 42));

        var oldLaunch = PrincipalFixture.Begin(owner);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.IsFalse(owner.TryApprove(oldLaunch.Navigation, oldLaunch.Code));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(oldLaunch.Navigation, oldLaunch.Proof));
        clock.Advance(TimeSpan.FromSeconds(43_140));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => grant.Admit(() => 0));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => new OwnerBrowserAccess(11, clock).ResolvePrincipal(grantToken));
    }

    [TestMethod]
    public void NativeApprovalSelectsExactlyOneChallengingTabAndCancellationClosesTheLaunch()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        var selected = PrincipalFixture.Begin(owner);
        var (otherProof, otherDigest) = PrincipalFixture.NewProof();
        string otherCode = owner.CreateChallenge(selected.Navigation, otherDigest);
        Assert.AreNotEqual(selected.Code, otherCode);
        Assert.AreEqual(otherCode, owner.CreateChallenge(selected.Navigation, otherDigest));
        Assert.IsFalse(owner.TryApprove(selected.Navigation, "invalid"));
        Assert.IsNull(owner.Exchange(selected.Navigation, otherProof));
        Assert.IsTrue(owner.TryApprove(selected.Navigation, selected.Code));
        Assert.IsFalse(owner.TryApprove(selected.Navigation, otherCode));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(selected.Navigation, otherProof));
        Assert.IsNotNull(owner.Exchange(selected.Navigation, selected.Proof));

        var cancelled = PrincipalFixture.Begin(owner);
        owner.CancelLaunch(cancelled.Navigation);
        Assert.IsFalse(owner.TryApprove(cancelled.Navigation, cancelled.Code));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(cancelled.Navigation, cancelled.Proof));
    }

    [TestMethod]
    public void ChallengesHaveABoundedCapacityPerLaunch()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        var selected = PrincipalFixture.Begin(owner);
        for (int tab = 1; tab < 8; tab++)
            owner.CreateChallenge(selected.Navigation, PrincipalFixture.NewProof().Digest);
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() =>
            owner.CreateChallenge(selected.Navigation, PrincipalFixture.NewProof().Digest));
        Assert.IsTrue(owner.TryApprove(selected.Navigation, selected.Code));
        Assert.IsNotNull(owner.Exchange(selected.Navigation, selected.Proof));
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
            grants.Add(PrincipalFixture.Authorize(owner));
        var blocked = PrincipalFixture.Begin(owner);
        Assert.IsTrue(owner.TryApprove(blocked.Navigation, blocked.Code));
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() => owner.Exchange(blocked.Navigation, blocked.Proof));
        owner.Revoke(grants[0]);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(blocked.Navigation, blocked.Proof));
        Assert.HasCount(64, PrincipalFixture.Authorize(owner));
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
