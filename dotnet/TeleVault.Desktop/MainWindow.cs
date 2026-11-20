using TeleVault.Worker;

namespace TeleVault.Desktop;

internal sealed class MainWindow : Form
{
    private readonly ArchiveWorkerHost _worker;
    private readonly Label _status = new() { AutoSize = true };
    private readonly Button _toggle = new() { AutoSize = true };
    private bool _running;
    private bool _changing;
    private bool _closeReady;

    public MainWindow(ArchiveWorkerHost worker)
    {
        _worker = worker;
        Text = "TeleVault";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(360, 150);
        MinimumSize = Size;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var controls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(20)
        };
        controls.Controls.Add(_status);
        controls.Controls.Add(_toggle);
        Controls.Add(controls);

        _toggle.Click += async (_, _) => await SetRunningAsync(!_running);
        Shown += async (_, _) => await SetRunningAsync(true);
        UpdateControls("Archive worker stopped");
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_closeReady || e.Cancel)
            return;

        e.Cancel = true;
        if (_changing)
            return;

        if (await SetRunningAsync(false))
        {
            _closeReady = true;
            Close();
        }
    }

    private async Task<bool> SetRunningAsync(bool running)
    {
        _changing = true;
        UpdateControls(running ? "Starting archive worker…" : "Stopping archive worker…");
        string status;
        bool succeeded;

        try
        {
            if (running)
                await Task.Run(() => _worker.StartAsync());
            else
                await Task.Run(_worker.StopAsync);
            status = running ? "Archive worker running" : "Archive worker stopped";
            succeeded = true;
        }
        catch (Exception)
        {
            status = running ? "Archive worker could not start" : "Archive worker could not stop cleanly";
            succeeded = false;
        }

        _running = running && succeeded;
        _changing = false;
        UpdateControls(status);
        return succeeded;
    }

    private void UpdateControls(string status)
    {
        _status.Text = status;
        _toggle.Text = _running ? "Stop" : "Start";
        _toggle.Enabled = !_changing;
    }
}
