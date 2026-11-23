using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace TeleVault.Worker.Tests;

internal static class PrincipalFixture
{
    internal static Principal Local(long workspace)
    {
        var access = new OwnerBrowserAccess(workspace, TimeProvider.System);
        return access.ResolvePrincipal(Authorize(access));
    }

    internal static string Authorize(OwnerBrowserAccess access)
    {
        var tab = Begin(access);
        Assert.IsTrue(access.TryApprove(tab.Navigation, tab.Code));
        return access.Exchange(tab.Navigation, tab.Proof)!;
    }

    internal static (string Navigation, string Proof, string Code) Begin(OwnerBrowserAccess access)
    {
        string navigation = access.MintLaunchPath().Split('/')[^1];
        var (proof, digest) = NewProof();
        return (navigation, proof, access.CreateChallenge(navigation, digest));
    }

    internal static (string Proof, string Digest) NewProof()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return (Convert.ToHexStringLower(bytes), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
}
