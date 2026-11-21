using System.ComponentModel;
using System.Runtime.InteropServices;
using TeleVault.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

internal sealed class MainWindow : Form
{
    private const int QueryEndSession = 0x0011;
    private const int EndSession = 0x0016;
    private const int ShowRestore = 9;
    private static readonly TimeSpan EndSessionBudget = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DiagnosticDrainBudget = TimeSpan.FromSeconds(1);
    private readonly DesktopService _service;
    private readonly WindowsArchiveProfile _archive;
    private readonly DiagnosticLog _diagnostics;
    private readonly ComboBox _logLevel = new() { AccessibleName = "Diagnostic level", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _diagnosticHealth = new() { AutoSize = true, AccessibleName = "Diagnostic health" };
    private readonly System.Windows.Forms.Timer _diagnosticRefresh = new() { Interval = 500 };
    private readonly Label _status = new() { AutoSize = true };
    private readonly Button _toggle = new() { AutoSize = true };
    private readonly Button _openBrowser = new() { Text = "Open browser", AutoSize = true };
    private readonly Button _changeFolder = new() { Text = "Change folder…", AutoSize = true };
    private readonly TextBox _folder = new() { AccessibleName = "Active archive folder", ReadOnly = true, Dock = DockStyle.Top };
    private readonly Icon _appIcon;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly CancellationTokenSource _sessionEnding = new();
    private MoveProgressWindow? _move;
    private Task? _copy;
    private bool _running;
    private bool _changing;
    private bool _openingBrowser;
    private bool _closeReady;
    private bool _revealing;
    private bool _updatingLevel;
    private string? _selectedDirectory;

    internal bool EndSessionCommitted { get; private set; }
    internal bool ControlledFatal { get; private set; }

    internal MainWindow(DesktopService service, WindowsArchiveProfile archive, DiagnosticLog diagnostics)
    {
        _service = service;
        _archive = archive;
        _diagnostics = diagnostics;
        _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
        Text = "TeleVault";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(520, 348);
        MinimumSize = Size;
        MaximizeBox = false;
        Icon = _appIcon;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var settings = new GroupBox { Text = "Settings", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var folders = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        for (int row = 0; row < folders.RowCount; row++)
            folders.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        folders.Controls.Add(new Label { Text = "Archive folder", AutoSize = true }, 0, 0);
        folders.Controls.Add(_folder, 0, 1);
        folders.Controls.Add(_changeFolder, 0, 2);
        folders.Controls.Add(new Label { Text = "Diagnostic level", AutoSize = true }, 0, 3);
        folders.Controls.Add(_logLevel, 0, 4);
        folders.Controls.Add(new TextBox
        {
            AccessibleName = "Diagnostic folder", ReadOnly = true, Text = _diagnostics.Preferences.Folder, Dock = DockStyle.Top,
        }, 0, 5);
        folders.Controls.Add(_diagnosticHealth, 0, 6);
        _logLevel.Items.AddRange(Enum.GetValues<DiagnosticLevel>().Select(DiagnosticPreferences.Name).ToArray());
        _logLevel.SelectedIndexChanged += (_, _) => ChangeDiagnosticLevel();
        _diagnosticRefresh.Tick += (_, _) => RefreshDiagnostics();
        RefreshDiagnostics();
        _diagnosticRefresh.Start();
        settings.Controls.Add(folders);
        layout.Controls.Add(_status, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        actions.Controls.Add(_toggle);
        actions.Controls.Add(_openBrowser);
        layout.Controls.Add(actions, 0, 1);
        layout.Controls.Add(settings, 0, 2);
        Controls.Add(layout);

        _trayMenu.Items.Add("Open TeleVault", null, (_, _) => Reveal());
        _trayMenu.Items.Add("Exit TeleVault", null, async (_, _) => await ExitAsync());
        _tray = new NotifyIcon { Icon = _appIcon, Text = "TeleVault", ContextMenuStrip = _trayMenu };
        _tray.MouseClick += RevealFromTray;
        _tray.MouseDoubleClick += RevealFromTray;
        _toggle.Click += async (_, _) => await ToggleAsync();
        _openBrowser.Click += async (_, _) => await OpenBrowserAsync();
        _changeFolder.Click += (_, _) => ChooseFolder();
        Shown += async (_, _) =>
        {
            _tray.Visible = true;
            if (await SetRunningAsync(true))
                await OpenBrowserAsync();
        };
        UpdateControls("Archive worker stopped");
    }

    internal void Reveal()
    {
        if (EndSessionCommitted)
            return;
        if (_move is { } progress)
        {
            progress.Activate();
            return;
        }

        _revealing = true;
        try
        {
            Show();
            if (IsIconic(Handle) || WindowState == FormWindowState.Minimized)
                ShowWindow(Handle, ShowRestore);
            Activate();
        }
        finally
        {
            _revealing = false;
        }
    }

    internal async Task ActivateFromLaunchAsync(Guid request)
    {
        Reveal();
        await OpenBrowserAsync(request);
    }

    private async Task OpenBrowserAsync(Guid request = default)
    {
        if (!_running || _changing || _openingBrowser || _move is not null || EndSessionCommitted)
            return;

        _openingBrowser = true;
        _openBrowser.Enabled = false;
        try
        {
            await Task.Run(() => _service.OpenBrowserAsync(_sessionEnding.Token, request));
        }
        catch (OperationCanceledException) when (EndSessionCommitted)
        {
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            if (_running && !_changing && _move is null)
                _status.Text = "Archive worker running. The browser could not open.";
        }
        finally
        {
            _openingBrowser = false;
            UpdateControls(_status.Text);
        }
    }

    private void RevealFromTray(object? sender, MouseEventArgs args)
    {
        if (args.Button == MouseButtons.Left)
            BeginInvoke(Reveal);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized && _move is null && !_revealing)
            Hide();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_closeReady || EndSessionCommitted || e.Cancel || e.CloseReason != CloseReason.UserClosing)
            return;
        e.Cancel = true;
        if (_move is null)
            Hide();
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == QueryEndSession)
        {
            message.Result = 1;
            return;
        }
        if (message.Msg == EndSession)
        {
            if (message.WParam != 0 && !EndSessionCommitted)
            {
                EndSessionCommitted = true;
                _tray.Visible = false;
                _diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Desktop, DiagnosticEvent.EndSessionStarted));
                Task copy = _copy ?? Task.CompletedTask;
                Task drain = Task.Run(async () =>
                {
                    await _sessionEnding.CancelAsync().ConfigureAwait(false);
                    await Task.WhenAll(copy, _service.DisposeAsync().AsTask()).ConfigureAwait(false);
                });
                try
                {
                    bool drained = drain.Wait(EndSessionBudget - DiagnosticDrainBudget);
                    _diagnostics.Write(new(drained ? DiagnosticLevel.Info : DiagnosticLevel.Warn, DiagnosticComponent.Desktop,
                        drained ? DiagnosticEvent.EndSessionDrained : DiagnosticEvent.EndSessionTimedOut));
                }
                catch (AggregateException error) when (error.Flatten().InnerExceptions.All(fault => fault is OperationCanceledException))
                {
                    _diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Desktop, DiagnosticEvent.EndSessionDrained,
                        Outcome: DiagnosticOutcome.Canceled));
                }
                catch (AggregateException)
                {
                    _diagnostics.Write(new(DiagnosticLevel.Error, DiagnosticComponent.Desktop, DiagnosticEvent.ShutdownFailed));
                }
                _diagnostics.Finish(DiagnosticDrainBudget);
                PostQuitMessage(0);
            }
            message.Result = 0;
            return;
        }
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Dispose();
            _trayMenu.Dispose();
            _appIcon.Dispose();
            _diagnosticRefresh.Dispose();
            if (!EndSessionCommitted)
                _sessionEnding.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task ToggleAsync()
    {
        if (_changing || EndSessionCommitted)
            return;
        if (_running && MessageBox.Show(this, "The browser reader, capture, backfill, and downloads will go offline.",
            "Stop the TeleVault service?", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;
        if (!EndSessionCommitted)
            await SetRunningAsync(!_running);
    }

    private async Task<bool> SetRunningAsync(bool running)
    {
        _changing = true;
        UpdateControls(running ? "Starting archive worker…" : "Stopping archive worker…");
        try
        {
            if (running)
                await Task.Run(() => _service.StartAsync(_sessionEnding.Token));
            else
                await Task.Run(_service.StopAsync);
            _running = running;
            RefreshFolder();
            _status.Text = running ? "Archive worker running" : "Archive worker stopped";
            return true;
        }
        catch (Exception)
        {
            _running = false;
            RefreshFolder();
            _status.Text = running ? "Archive worker could not start" : "Archive worker could not stop cleanly";
            if (_service.UnsafeToRestart && !EndSessionCommitted)
            {
                ControlledFatal = true;
                _closeReady = true;
                BeginInvoke(Close);
            }
            return false;
        }
        finally
        {
            _changing = false;
            UpdateControls(_status.Text);
        }
    }

    private async Task ExitAsync()
    {
        if (_changing || _move is not null || EndSessionCommitted)
            return;
        if (_running && !await SetRunningAsync(false))
            return;
        _closeReady = true;
        Close();
    }

    private void ChooseFolder()
    {
        if (_changing || EndSessionCommitted || _selectedDirectory is not { } selected)
            return;
        using var chooser = new FolderBrowserDialog
        {
            Description = "Choose the folder that will contain TeleVault Archive.",
            UseDescriptionForTitle = true,
        };
        if (chooser.ShowDialog(this) != DialogResult.OK || EndSessionCommitted)
            return;

        string destination = Path.Combine(chooser.SelectedPath, "TeleVault Archive");
        if (string.Equals(selected, destination, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "That archive folder is already selected.", "Archive folder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string message = $"Current folder\n{selected}\n\nNew folder\n{destination}\n\nA verified copy will become the active archive. The source will be kept.";
        if (_running)
            message += "\n\nThe browser reader, capture, backfill, and downloads will go offline until you press Start.";
        if (MessageBox.Show(this, message, "Move the archive?", MessageBoxButtons.OKCancel,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK || EndSessionCommitted)
            return;

        using var progress = new MoveProgressWindow(_appIcon);
        _move = progress;
        try
        {
            progress.Shown += async (_, _) => await MoveArchiveAsync(destination, progress);
            progress.ShowDialog(this);
        }
        finally
        {
            _move = null;
            UpdateControls(_status.Text);
        }
    }

    private async Task MoveArchiveAsync(string destination, MoveProgressWindow progress)
    {
        string? failure = null;
        var move = new MoveDiagnostics(_diagnostics, new Progress<ArchiveMovePhase>(progress.UpdatePhase));
        try
        {
            if (_running && !await SetRunningAsync(false))
                throw new InvalidOperationException("The archive worker could not stop.");
            if (EndSessionCommitted)
                return;

            _copy = Task.Run(() =>
            {
                try
                {
                    _archive.MoveArchive(destination, move, _sessionEnding.Token);
                    move.Committed();
                }
                catch (Exception error)
                {
                    move.Failed(error);
                    throw;
                }
            });
            await _copy;
            RefreshFolder();
            _status.Text = "Archive moved. Press Start to resume.";
        }
        catch (OperationCanceledException) when (EndSessionCommitted)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                      InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or ArgumentException)
        {
            failure = "The archive move failed. Check the destination and try again. The active folder is shown in Settings.";
            RefreshFolder();
        }
        finally
        {
            _copy = null;
            progress.Complete();
        }

        if (failure is not null && !EndSessionCommitted)
            MessageBox.Show(this, failure, "Archive folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void ChangeDiagnosticLevel()
    {
        if (_updatingLevel || _logLevel.SelectedIndex < 0)
            return;
        if (!_diagnostics.TrySetLevel((DiagnosticLevel)_logLevel.SelectedIndex))
            MessageBox.Show(this, "The diagnostic level could not be saved.", "Diagnostic level", MessageBoxButtons.OK, MessageBoxIcon.Error);
        RefreshDiagnostics();
    }

    private void RefreshDiagnostics()
    {
        if (!_logLevel.DroppedDown && _logLevel.SelectedIndex != (int)_diagnostics.Level)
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

    private void RefreshFolder()
    {
        try { _selectedDirectory = _archive.SelectedDirectory; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            _selectedDirectory = null;
        }
        _folder.Text = _selectedDirectory ?? "Archive folder unavailable";
    }

    private void UpdateControls(string status)
    {
        _status.Text = status;
        _toggle.Text = _running ? "Stop" : "Start";
        _toggle.Enabled = !_changing && _move is null;
        _openBrowser.Enabled = _running && !_changing && !_openingBrowser && _move is null;
        _changeFolder.Enabled = !_changing && _move is null && _selectedDirectory is not null;
    }

    private sealed class MoveProgressWindow : Form
    {
        private readonly Label _phase = new() { AutoSize = true, Text = "Stopping the TeleVault service…" };
        private bool _complete;

        internal MoveProgressWindow(Icon icon)
        {
            Text = "Moving archive";
            Icon = icon;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(390, 92);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1 };
            layout.Controls.Add(_phase);
            layout.Controls.Add(new ProgressBar { Dock = DockStyle.Top, Style = ProgressBarStyle.Marquee });
            Controls.Add(layout);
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
            _complete = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            e.Cancel |= !_complete && e.CloseReason == CloseReason.UserClosing;
        }
    }
}
