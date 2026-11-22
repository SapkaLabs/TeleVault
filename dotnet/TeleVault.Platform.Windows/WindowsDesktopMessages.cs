using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsDesktopMessages : IEndSessionNotification
{
    private const int QueryEndSession = 0x0011;
    private const int EndSession = 0x0016;
    private const int ShowRestore = 9;

    public event Action? Ending;

    public bool Handle(int message, nint parameter, out nint result)
    {
        result = 0;
        switch (message)
        {
            case QueryEndSession:
                result = 1;
                return true;
            case EndSession:
                if (parameter != 0)
                    Ending?.Invoke();
                return true;
            default:
                return false;
        }
    }

    public void ExitMessageLoop() => PostQuitMessage(0);

    public static void RestoreWindow(nint window, bool minimized)
    {
        if (IsIconic(window) || minimized)
            ShowWindow(window, ShowRestore);
    }

    public static void AttachParentConsole()
    {
        if (GetStdHandle(-11) is 0 or -1)
            AttachConsole(uint.MaxValue);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);
}
