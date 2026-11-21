using Microsoft.VisualStudio.TestTools.UnitTesting;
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
        var grant = owner.Authorize(grantToken);
        Assert.AreEqual(11L, grant.Workspace);
        Assert.AreEqual(42, grant.Admit(() => 42));

        var oldLaunch = owner.MintLaunchPath().Split('#')[1];
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Exchange(oldLaunch));
        clock.Advance(TimeSpan.FromSeconds(43_140));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => grant.Admit(() => 0));
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => new OwnerBrowserAccess(11, clock).Authorize(grantToken));
    }

    [TestMethod]
    public void RevocationAndShutdownInvalidatePreviouslyAuthorizedHandles()
    {
        var owner = new OwnerBrowserAccess(1, new TestClock());
        string token = owner.Exchange(owner.MintLaunchPath().Split('#')[1]);
        var grant = owner.Authorize(token);
        owner.Revoke(token);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => grant.Admit(() => true));

        var later = owner.Authorize(owner.Exchange(owner.MintLaunchPath().Split('#')[1]));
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
        using var first = owner.Authorize(token).OpenEventStream();
        using var second = owner.Authorize(token).OpenEventStream();
        using var third = owner.Authorize(token).OpenEventStream();
        using var fourth = owner.Authorize(token).OpenEventStream();
        Assert.ThrowsExactly<BrowserAccessCapacityException>(() => owner.Authorize(token).OpenEventStream());
        third.Dispose();
        using var replacement = owner.Authorize(token).OpenEventStream();
        owner.Revoke(token);
        Assert.IsTrue(first.Revoked.IsCancellationRequested);
        Assert.IsTrue(replacement.Revoked.IsCancellationRequested);
        Assert.ThrowsExactly<BrowserAccessExpiredException>(() => owner.Authorize(token));
    }

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }
}
