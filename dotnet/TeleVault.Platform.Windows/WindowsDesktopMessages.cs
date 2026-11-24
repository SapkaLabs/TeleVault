using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsDesktopMessages : IEndSessionNotification
{
    private const int QueryEndSession = 0x0011;
    private const int EndSession = 0x0016;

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

    /// <summary>Tells the user why the application could not start, before any window exists.</summary>
    public static void ShowError(string caption, string text) => MessageBoxW(0, text, caption, 0x10);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
