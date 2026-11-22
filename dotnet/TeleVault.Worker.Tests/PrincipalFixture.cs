using TeleVault.Contracts;
using TeleVault.Worker.Browser;

namespace TeleVault.Worker.Tests;

internal static class PrincipalFixture
{
    internal static Principal Local(long workspace)
    {
        var access = new OwnerBrowserAccess(workspace, TimeProvider.System);
        return access.ResolvePrincipal(access.Exchange(access.MintLaunchPath().Split('#')[1]));
    }
}
