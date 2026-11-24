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

    internal static string Authorize(OwnerBrowserAccess access) => access.IssueGrant();
}
