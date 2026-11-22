using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TeleVault.Diagnostics;
using TeleVault.Platform;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

internal sealed class MainWindow : Window
{
    private readonly DesktopService _service;
    private readonly DesktopLifecycle _lifecycle;
    private readonly DiagnosticLog _diagnostics;
    private readonly Action<Window> _watchEndSession;
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _toggle = new();
    private readonly Button _openBrowser = new() { Content = "Open browser" };
    private readonly Button _changeFolder = new() { Content = "Change folder…" };
    private readonly TextBox _folder = new() { IsReadOnly = true };
    private readonly ComboBox _logLevel = new();
    private readonly TextBlock _diagnosticHealth = new();
    private readonly DispatcherTimer _diagnosticRefresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ITrayIcon _tray;
    private Window? _dialog;
    private bool _choosingFolder;
    private bool _updatingLevel;
    private Task? _browserInteraction;
    private string? _browserError;

    internal MainWindow(DesktopService service, DesktopLifecycle lifecycle, DiagnosticLog diagnostics, WindowIcon icon,
        Func<Action, Func<Task>, ITrayIcon> createTray, Action<Window> watchEndSession)
    {
        _service = service;
        _lifecycle = lifecycle;
        _diagnostics = diagnostics;
        _watchEndSession = watchEndSession;
        _tray = createTray(Reveal, ExitAsync);
        Title = "TeleVault";
        Width = 560;
        Height = 420;
        MinWidth = 460;
        MinHeight = 360;
        CanMaximize = false;
        Icon = icon;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _watchEndSession(this);

        AutomationProperties.SetName(_folder, "Active archive folder");
        AutomationProperties.SetName(_logLevel, "Diagnostic level");
        AutomationProperties.SetName(_diagnosticHealth, "Diagnostic health");
        var diagnosticFolder = new TextBox { Text = diagnostics.Preferences.Folder, IsReadOnly = true };
        AutomationProperties.SetName(diagnosticFolder, "Diagnostic folder");
        _logLevel.ItemsSource = Enum.GetValues<DiagnosticLevel>().Select(DiagnosticPreferences.Name).ToArray();
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Children = { _toggle, _openBrowser }
        };
        if (!_tray.IsSupported)
        {
            var exit = new Button { Content = "Exit TeleVault" };
            exit.Click += async (_, _) => await ExitAsync();
            actions.Children.Add(exit);
        }
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(24), Spacing = 8,
                Children =
                {
                    _status, actions,
                    new TextBlock { Text = "Settings", FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) },
                    new TextBlock { Text = "Archive folder" }, _folder, _changeFolder,
                    new TextBlock { Text = "Diagnostic level" }, _logLevel,
                    new TextBlock { Text = "Diagnostic folder" }, diagnosticFolder, _diagnosticHealth
                }
            }
        };

        _lifecycle.Changed += RefreshControls;
        _toggle.Click += async (_, _) => await ToggleAsync();
        _openBrowser.Click += async (_, _) => await OpenBrowserAsync();
        _changeFolder.Click += async (_, _) => await ChooseFolderAsync();
        _logLevel.SelectionChanged += async (_, _) => await ChangeDiagnosticLevelAsync();
        _diagnosticRefresh.Tick += (_, _) => RefreshDiagnostics();
        Opened += OnFirstOpened;
        Closed += (_, _) =>
        {
            _lifecycle.Changed -= RefreshControls;
            _diagnosticRefresh.Stop();
            _tray.Dispose();
        };
        Closing += OnClosing;
        RefreshControls();
        RefreshDiagnostics();
    }

    private async void OnFirstOpened(object? sender, EventArgs args)
    {
        Opened -= OnFirstOpened;
        _tray.Visible = _tray.IsSupported;
        _diagnosticRefresh.Start();
        if (await _lifecycle.StartAsync())
            await OpenBrowserAsync();
    }

    internal async Task ActivateFromLaunchAsync(Guid request)
    {
        Reveal();
        if (_dialog is BrowserApprovalWindow approval)
        {
            approval.Close(false);
            if (_browserInteraction is { } interaction)
                await interaction;
        }
        if (_dialog is null && !_choosingFolder)
            await OpenBrowserAsync(request);
    }

    private void Reveal()
    {
        if (_lifecycle.Phase is DesktopPhase.Ending or DesktopPhase.Exited)
            return;
        if (_dialog is { } dialog)
        {
            dialog.Activate();
            return;
        }
        WindowState = WindowState.Normal;
        if (!IsVisible)
            Show();
        Activate();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized &&
            _tray?.IsSupported == true && _dialog is null && !_choosingFolder)
            Hide();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_lifecycle.Phase is DesktopPhase.Ending or DesktopPhase.Exited)
            return;
        args.Cancel = true;
        if (_dialog is not null || _choosingFolder)
            return;
        if (_tray.IsSupported)
            Hide();
        else
            WindowState = WindowState.Minimized;
    }

    private async Task ToggleAsync()
    {
        _browserError = null;
        if (_lifecycle.Phase == DesktopPhase.Started)
        {
            if (await ConfirmAsync("Stop the TeleVault service?",
                "The browser reader, capture, backfill, and downloads will go offline.", "Stop"))
                await _lifecycle.StopAsync();
        }
        else
            await _lifecycle.StartAsync();
    }

    private async Task ExitAsync()
    {
        if (_dialog is null && !_choosingFolder && await _lifecycle.ExitAsync())
            Close();
    }

    private async Task OpenBrowserAsync(Guid request = default)
    {
        if (!_lifecycle.CanOpenBrowser || _browserInteraction is not null || _dialog is not null || _choosingFolder)
            return;
        _browserError = null;
        _openBrowser.IsEnabled = false;
        _browserInteraction = OpenAndApproveAsync(request);
        try { await _browserInteraction; }
        finally
        {
            _browserInteraction = null;
            RefreshControls();
        }
    }

    private async Task OpenAndApproveAsync(Guid request)
    {
        Uri? launch = null;
        bool approved = false;
        try
        {
            launch = await Task.Run(() => _service.OpenBrowserAsync(_lifecycle.Ending, request));
            if (launch is null || !_lifecycle.CanOpenBrowser || !IsVisible)
                return;
            var approval = new BrowserApprovalWindow(code => _service.TryApproveBrowserLaunchAsync(launch, code, _lifecycle.Ending));
            approved = await ShowOwnedDialogAsync<bool>(approval);
        }
        catch (OperationCanceledException) when (_lifecycle.Ending.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (_lifecycle.CanOpenBrowser)
                _browserError = "Started. The browser could not open. Select Open browser to retry.";
        }
        finally
        {
            if (launch is not null && !approved && !_lifecycle.Ending.IsCancellationRequested)
                await _service.CancelBrowserLaunchAsync(launch);
        }
    }

    private async Task ChooseFolderAsync()
    {
        if (!_lifecycle.CanChangeFolder || _lifecycle.SelectedFolder is not { } selected)
            return;
        _choosingFolder = true;
        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await StorageProvider.OpenFolderPickerAsync(new()
            {
                Title = "Choose the folder that will contain TeleVault Archive"
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            if (!_lifecycle.Ending.IsCancellationRequested)
                await InformAsync("Archive folder", "The folder chooser could not open. Try again.");
            return;
        }
        finally { _choosingFolder = false; }
        if (folders is not [var folder])
            return;
        using (folder)
        {
            if (_lifecycle.Ending.IsCancellationRequested)
                return;
            if (folder.TryGetLocalPath() is not { } parent)
            {
                await InformAsync("Archive folder", "Choose a folder on a local drive.");
                return;
            }
            string destination = Path.Combine(parent, "TeleVault Archive");
            if (string.Equals(selected, destination, StringComparison.OrdinalIgnoreCase))
            {
                await InformAsync("Archive folder", "That archive folder is already selected.");
                return;
            }
            await ConfirmMoveAsync(selected, destination);
        }
    }

    private async Task ConfirmMoveAsync(string selected, string destination)
    {
        string message = $"Current folder\n{selected}\n\nNew folder\n{destination}\n\nA verified copy will become the active archive. The source will be kept.";
        if (_lifecycle.CanOpenBrowser)
            message += "\n\nThe browser reader, capture, backfill, and downloads will go offline until you select Start.";
        if (!await ConfirmAsync("Move the archive?", message, "Move") || !_lifecycle.CanChangeFolder)
            return;
        _browserError = null;
        var progress = new MoveProgressWindow();
        Task modal = ShowOwnedDialogAsync<object?>(progress);
        try
        {
            await _lifecycle.MoveAsync(destination, new Progress<ArchiveMovePhase>(progress.UpdatePhase));
        }
        finally
        {
            progress.Complete();
            await modal;
        }
    }

    private Task<bool> ConfirmAsync(string title, string message, string action) =>
        ShowOwnedDialogAsync<bool>(new ConfirmationWindow(title, message, action));

    private Task InformAsync(string title, string message) =>
        ShowOwnedDialogAsync<bool>(new ConfirmationWindow(title, message));

    private async Task<T> ShowOwnedDialogAsync<T>(Window dialog)
    {
        dialog.Icon = Icon;
        _watchEndSession(dialog);
        _dialog = dialog;
        RefreshControls();
        try { return await dialog.ShowDialog<T>(this); }
        finally
        {
            _dialog = null;
            RefreshControls();
        }
    }

    private async Task ChangeDiagnosticLevelAsync()
    {
        if (_updatingLevel || _logLevel.SelectedIndex < 0)
            return;
        if (!_diagnostics.TrySetLevel((DiagnosticLevel)_logLevel.SelectedIndex))
            await InformAsync("Diagnostic level", "The diagnostic level could not be saved.");
        RefreshDiagnostics();
    }

    private void RefreshDiagnostics()
    {
        if (!_logLevel.IsDropDownOpen && _logLevel.SelectedIndex != (int)_diagnostics.Level)
        {
            _updatingLevel = true;
            try { _logLevel.SelectedIndex = (int)_diagnostics.Level; }
            finally { _updatingLevel = false; }
        }
        long failures = _diagnostics.Failures;
        long dropped = _diagnostics.Dropped;
        _diagnosticHealth.Text = failures == 0 && dropped == 0 ? "Diagnostics ready" :
            $"Diagnostics degraded. Write or settings errors: {failures}. Records dropped: {dropped}.";
    }

    private void RefreshControls()
    {
        _status.Text = _lifecycle.CanOpenBrowser && _browserError is not null ? _browserError : _lifecycle.Status;
        _folder.Text = _lifecycle.SelectedFolder ?? "Archive folder unavailable";
        _toggle.Content = _lifecycle.Phase is DesktopPhase.Started or DesktopPhase.Stopping ? "Stop" : "Start";
        _toggle.IsEnabled = _lifecycle.CanStartOrStop && _dialog is null;
        _openBrowser.IsEnabled = _lifecycle.CanOpenBrowser && _browserInteraction is null && _dialog is null;
        _changeFolder.IsEnabled = _lifecycle.CanChangeFolder && _dialog is null;
    }
}
