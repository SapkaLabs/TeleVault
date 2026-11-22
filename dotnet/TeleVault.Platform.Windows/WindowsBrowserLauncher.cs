using System.Diagnostics;
using System.Runtime.Versioning;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsBrowserLauncher : IBrowserLauncher
{
    public void Open(Uri launch)
    {
        using var process = Process.Start(new ProcessStartInfo(launch.AbsoluteUri) { UseShellExecute = true });
    }
}
