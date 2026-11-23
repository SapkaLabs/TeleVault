using Avalonia;
using Avalonia.Controls;
using TeleVault.Platform;

namespace TeleVault.Desktop;

internal sealed class AvaloniaTrayIcon : ITrayIcon
{
    private readonly TrayIcon? _icon;

    internal AvaloniaTrayIcon(bool available, Avalonia.Application app, WindowIcon icon, Action open, Func<Task> exit)
    {
        if (!available)
            return;
        var reveal = new NativeMenuItem("Open TeleVault");
        reveal.Click += (_, _) => open();
        var quit = new NativeMenuItem("Exit TeleVault");
        quit.Click += async (_, _) => await exit();
        _icon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = "TeleVault",
            IsVisible = false,
            Menu = new NativeMenu { Items = { reveal, quit } }
        };
        _icon.Clicked += (_, _) => open();
        TrayIcon.SetIcons(app, new TrayIcons { _icon });
    }

    public bool IsSupported => _icon is not null;
    public bool Visible
    {
        set
        {
            if (_icon is not null)
                _icon.IsVisible = value;
        }
    }

    public void Dispose() => _icon?.Dispose();
}
