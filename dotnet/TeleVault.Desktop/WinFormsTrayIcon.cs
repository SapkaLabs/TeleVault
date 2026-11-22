using TeleVault.Platform;

namespace TeleVault.Desktop;

internal sealed class WinFormsTrayIcon : ITrayIcon
{
    private readonly ContextMenuStrip _menu = new();
    private readonly NotifyIcon _icon;

    internal WinFormsTrayIcon(Icon icon, Action open, Action click, Func<Task> exit)
    {
        _menu.Items.Add("Open TeleVault", null, (_, _) => open());
        _menu.Items.Add("Exit TeleVault", null, async (_, _) => await exit());
        _icon = new NotifyIcon { Icon = icon, Text = "TeleVault", ContextMenuStrip = _menu };
        _icon.MouseClick += Reveal;
        _icon.MouseDoubleClick += Reveal;

        void Reveal(object? sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left)
                click();
        }
    }

    public bool IsSupported => true;
    public bool Visible { set => _icon.Visible = value; }

    public void Dispose()
    {
        _icon.Dispose();
        _menu.Dispose();
    }
}
