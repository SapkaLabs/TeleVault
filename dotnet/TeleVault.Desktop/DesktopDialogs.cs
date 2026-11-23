using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeleVault.Worker.Storage;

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

internal sealed class BrowserApprovalWindow : DesktopDialog
{
    internal BrowserApprovalWindow(Func<string, Task<bool>> approve) : base("Approve reader tab")
    {
        var code = new TextBox { MaxLength = 8 };
        AutomationProperties.SetName(code, "Browser approval code");
        var status = Message(string.Empty);
        var confirm = new Button { Content = "Approve", IsDefault = true, IsEnabled = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        bool closed = false;
        cancel.Click += (_, _) => Close(false);
        expiry.Tick += (_, _) => Close(false);
        code.TextChanged += (_, _) => confirm.IsEnabled = code.Text is { Length: 8 } value && value.All(char.IsAsciiDigit);
        confirm.Click += async (_, _) =>
        {
            if (!confirm.IsEnabled || code.Text is not { } value)
                return;
            confirm.IsEnabled = false;
            code.IsEnabled = false;
            cancel.IsEnabled = false;
            try
            {
                bool approved = await approve(value);
                if (closed)
                    return;
                code.Clear();
                if (approved)
                    Close(true);
                else
                    status.Text = "The code did not match. Check the browser tab or open a new one.";
            }
            catch (OperationCanceledException)
            {
                if (!closed)
                    Close(false);
            }
            finally
            {
                if (!closed)
                {
                    code.IsEnabled = true;
                    cancel.IsEnabled = true;
                    code.Focus();
                }
            }
        };
        Opened += (_, _) =>
        {
            expiry.Start();
            code.Focus();
        };
        Closed += (_, _) =>
        {
            closed = true;
            expiry.Stop();
            code.Clear();
        };
        Content = Layout(Message("Enter the eight-digit code shown in the reader tab you opened."), code, status,
            Actions(confirm, cancel));
    }
}

internal sealed class MoveProgressWindow : DesktopDialog
{
    private readonly TextBlock _phase = Message("Stopping the TeleVault service…");
    private bool _complete;

    internal MoveProgressWindow() : base("Moving archive")
    {
        Content = Layout(_phase, new ProgressBar { IsIndeterminate = true });
        Closing += (_, args) => args.Cancel = !_complete && !args.IsProgrammatic;
    }

    internal void UpdatePhase(ArchiveMovePhase phase)
    {
        if (_complete)
            return;
        _phase.Text = phase switch
        {
            ArchiveMovePhase.Preparing => "Checking the source and destination…",
            ArchiveMovePhase.Copying => "Copying archive files…",
            ArchiveMovePhase.Verifying => "Verifying the copied archive…",
            ArchiveMovePhase.Switching => "Selecting the verified archive…",
            _ => throw new ArgumentOutOfRangeException(nameof(phase)),
        };
    }

    internal void Complete()
    {
        if (_complete)
            return;
        _complete = true;
        Close();
    }
}
