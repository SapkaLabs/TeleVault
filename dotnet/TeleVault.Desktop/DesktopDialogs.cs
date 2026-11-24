using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace TeleVault.Desktop;

internal abstract class DesktopDialog : Window
{
    protected DesktopDialog(string title)
    {
        Title = title;
        Width = 450;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        CanMaximize = false;
        CanMinimize = false;
        ShowInTaskbar = false;
    }

    protected static StackPanel Layout(params Control[] controls)
    {
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        foreach (var control in controls)
            panel.Children.Add(control);
        return panel;
    }

    protected static StackPanel Actions(params Button[] buttons)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8
        };
        foreach (var button in buttons)
            panel.Children.Add(button);
        return panel;
    }

    protected static TextBlock Message(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}

internal sealed class ConfirmationWindow : DesktopDialog
{
    internal ConfirmationWindow(string title, string message, string? action = null) : base(title)
    {
        var dismiss = new Button { Content = action is null ? "OK" : "Cancel", IsDefault = true, IsCancel = true };
        dismiss.Click += (_, _) => Close(false);
        var actions = Actions(dismiss);
        if (action is not null)
        {
            var confirm = new Button { Content = action };
            confirm.Click += (_, _) => Close(true);
            actions.Children.Insert(0, confirm);
        }
        Content = Layout(Message(message), actions);
        Opened += (_, _) => dismiss.Focus();
    }
}
