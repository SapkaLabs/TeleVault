using System.ComponentModel;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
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
    private readonly DataDirectory _data;
    private readonly Action<Window> _watchEndSession;
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _toggle = new();
    private readonly Button _openBrowser = new() { Content = "Open browser" };
    private readonly Button _installViewer = new() { Content = "Set up browser installation" };
    private readonly TextBox _viewerHost = new();
    private readonly TextBox _viewerPort = new();
    private readonly Button _saveViewerAddress = new() { Content = "Save address" };
    private readonly TextBlock _viewerAddressStatus = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly ComboBox _logLevel = new();
    private readonly TextBlock _diagnosticHealth = new();
    private readonly DispatcherTimer _diagnosticRefresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly ITrayIcon _tray;
    private Window? _dialog;
    private bool _updatingLevel;
    private bool _settingUpInstallation;
    private Task? _browserInteraction;
    private string? _browserError;

    internal MainWindow(DesktopService service, DesktopLifecycle lifecycle, DiagnosticLog diagnostics, DataDirectory data,
        WindowIcon icon,
        Func<Action, Func<Task>, ITrayIcon> createTray, Action<Window> watchEndSession)
    {
        _service = service;
        _lifecycle = lifecycle;
        _diagnostics = diagnostics;
        _data = data;
        _watchEndSession = watchEndSession;
        _tray = createTray(Reveal, ExitAsync);
        Title = "TeleVault";
        Width = 560;
        Height = 540;
        MinWidth = 460;
        MinHeight = 360;
        CanMaximize = false;
        Icon = icon;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _watchEndSession(this);

        var folder = new TextBox { Text = data.Root, IsReadOnly = true };
        AutomationProperties.SetName(folder, "Data folder");
        AutomationProperties.SetName(_viewerHost, "Local hostname");
        AutomationProperties.SetName(_viewerPort, "Local port");
        var address = data.ReadViewerAddress();
        _viewerHost.Text = address.Host;
        _viewerPort.Text = address.Port.ToString(CultureInfo.InvariantCulture);
        var portField = new StackPanel
        {
            Margin = new Thickness(12, 0, 0, 0), Spacing = 4,
            Children = { new TextBlock { Text = "Local port" }, _viewerPort },
        };
        var addressFields = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,112"),
            Children =
            {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Local hostname" }, _viewerHost } },
                portField,
            },
        };
        Grid.SetColumn(portField, 1);
        AutomationProperties.SetName(_logLevel, "Diagnostic level");
        AutomationProperties.SetName(_diagnosticHealth, "Diagnostic health");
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
                    addressFields,
                    _saveViewerAddress,
                    _viewerAddressStatus,
                    _installViewer,
                    new TextBlock { Text = "Data folder (database, media, logs)" }, folder,
                    new TextBlock
                    {
                        Text = "To move it: exit TeleVault, move the folder, then start TeleVault with --data-dir <new folder>.",
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7
                    },
                    new TextBlock { Text = "Diagnostic level" }, _logLevel, _diagnosticHealth
                }
            }
        };

        _lifecycle.Changed += RefreshControls;
        _toggle.Click += async (_, _) => await ToggleAsync();
        _openBrowser.Click += async (_, _) => await OpenBrowserAsync();
        _installViewer.Click += async (_, _) => await SetUpBrowserInstallationAsync();
        _saveViewerAddress.Click += (_, _) => SaveViewerAddress();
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
        if (_dialog is null)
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
            _tray?.IsSupported == true && _dialog is null)
            Hide();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_lifecycle.Phase is DesktopPhase.Ending or DesktopPhase.Exited)
            return;
        args.Cancel = true;
        if (_dialog is not null)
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
        if (_dialog is null && !_settingUpInstallation && await _lifecycle.ExitAsync())
            Close();
    }

    private async Task SetUpBrowserInstallationAsync()
    {
        if (!await ConfirmAsync("Enable browser installation?",
            "TeleVault will use HTTPS at the configured local address. Approve the TeleVault Viewer certificate for your Windows account. " +
            "The service will restart. You can then install the Viewer from your browser.", "Enable"))
            return;
        _settingUpInstallation = true;
        RefreshControls();
        bool started = false;
        try
        {
            await Task.Run(_service.EnableViewerInstallation, _lifecycle.Ending);
            if (_lifecycle.Phase == DesktopPhase.Started && !await _lifecycle.StopAsync())
                return;
            started = await _lifecycle.StartAsync();
        }
        catch (OperationCanceledException) when (_lifecycle.Ending.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or
            InvalidOperationException or SocketException)
        {
            if (!_lifecycle.Ending.IsCancellationRequested)
                await InformAsync("Browser installation is unavailable", _lifecycle.Phase == DesktopPhase.Stopped
                    ? "Start TeleVault once and confirm the certificate when setting up browser installation."
                    : "The installation address could not be saved or the certificate was declined. You can retry setup.");
        }
        finally
        {
            _settingUpInstallation = false;
            RefreshControls();
        }
        if (started)
            await OpenBrowserAsync();
    }

    private void SaveViewerAddress()
    {
        try
        {
            if (!int.TryParse(_viewerPort.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port))
                throw new InvalidDataException("Enter a port from 1024 to 65535.");
            var address = _data.SaveViewerAddress(_viewerHost.Text ?? "", port);
            _viewerHost.Text = address.Host;
            _viewerPort.Text = address.Port.ToString(CultureInfo.InvariantCulture);
            _viewerAddressStatus.Text = "Saved. The address takes effect the next time the service starts.";
        }
        catch (InvalidDataException error)
        {
            _viewerAddressStatus.Text = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _viewerAddressStatus.Text = "The local address could not be saved.";
        }
    }

    private async Task OpenBrowserAsync(Guid request = default)
    {
        if (!_lifecycle.CanOpenBrowser || _browserInteraction is not null || _dialog is not null || _settingUpInstallation)
            return;
        _browserError = null;
        _openBrowser.IsEnabled = false;
        _browserInteraction = LaunchReaderAsync(request);
        try { await _browserInteraction; }
        finally
        {
            _browserInteraction = null;
            RefreshControls();
        }
    }

    private async Task LaunchReaderAsync(Guid request)
    {
        try
        {
            await _service.OpenBrowserAsync(_lifecycle.Ending, request);
        }
        catch (OperationCanceledException) when (_lifecycle.Ending.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (_lifecycle.CanOpenBrowser)
                _browserError = "Started. The browser could not open. Select Open browser to retry.";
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
        _toggle.Content = _lifecycle.Phase is DesktopPhase.Started or DesktopPhase.Stopping ? "Stop" : "Start";
        _toggle.IsEnabled = _lifecycle.CanStartOrStop && _dialog is null && !_settingUpInstallation;
        _openBrowser.IsEnabled = _lifecycle.CanOpenBrowser && _browserInteraction is null && _dialog is null && !_settingUpInstallation;
        _installViewer.IsEnabled = _lifecycle.CanStartOrStop && _browserInteraction is null && _dialog is null && !_settingUpInstallation;
        _saveViewerAddress.IsEnabled = _lifecycle.CanStartOrStop && _dialog is null && !_settingUpInstallation;
    }
}
