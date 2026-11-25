using TeleVault.Platform;
using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using TeleVault.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

/// <summary>Composes a new worker for each Start.</summary>
internal sealed class DesktopService : IDesktopService
{
    private readonly ArchiveWorkerHost _worker;
    private readonly LocalArchive _archive;
    private readonly DiagnosticLog _diagnostics;
    private readonly IBrowserLauncher _browser;
    private readonly Action<X509Certificate2> _trustViewerCertificate;
    private Guid _run;

    internal DesktopService(LocalArchive archive, DiagnosticLog diagnostics, IBrowserLauncher browser,
        Action<X509Certificate2> trustViewerCertificate, IArchiveDesktopShell? shell = null)
    {
        _archive = archive;
        _diagnostics = diagnostics;
        _browser = browser;
        _trustViewerCertificate = trustViewerCertificate;
        _worker = ArchiveWorkerHost.ForArchive(archive, Path.Combine(AppContext.BaseDirectory, "reader"),
            () => new WorkerDiagnostics(_run, _diagnostics), shell);
    }

    internal void EnableViewerInstallation() => _archive.EnableViewerInstallation(_trustViewerCertificate);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _run = Guid.NewGuid();
        var elapsed = Stopwatch.StartNew();
        Record(DiagnosticLevel.Info, DiagnosticEvent.WorkerStarting);
        try
        {
            await _worker.StartAsync(cancellationToken).ConfigureAwait(false);
            Record(DiagnosticLevel.Info, DiagnosticEvent.WorkerStarted, elapsed: elapsed);
        }
        catch (Exception error)
        {
            Record(DiagnosticLevel.Error, DiagnosticEvent.WorkerStartFailed, error, elapsed);
            if (UnsafeToRestart)
                Record(DiagnosticLevel.Fatal, DiagnosticEvent.UnsafeWriterState, error, elapsed);
            throw;
        }
    }

    public bool UnsafeToRestart => _worker.ShutdownFailed;

    public async Task StopAsync()
    {
        if (_run == Guid.Empty)
            return;
        var elapsed = Stopwatch.StartNew();
        Record(DiagnosticLevel.Info, DiagnosticEvent.WorkerStopping);
        try
        {
            await _worker.StopAsync().ConfigureAwait(false);
            Record(DiagnosticLevel.Info, DiagnosticEvent.WorkerStopped, elapsed: elapsed);
        }
        catch (Exception error)
        {
            Record(DiagnosticLevel.Error, DiagnosticEvent.WorkerStopFailed, error, elapsed);
            if (UnsafeToRestart)
                Record(DiagnosticLevel.Fatal, DiagnosticEvent.UnsafeWriterState, error, elapsed);
            throw;
        }
        finally { _run = Guid.Empty; }
    }

    internal async Task<Uri?> OpenBrowserAsync(CancellationToken cancellationToken, Guid request)
    {
        Guid run = _run;
        Guid operation = Guid.NewGuid();
        try
        {
            var launch = await _worker.MintBrowserLaunchAsync(cancellationToken).ConfigureAwait(false);
            if (launch is null)
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            _browser.Open(launch);
            _diagnostics.Write(run, new(DiagnosticLevel.Info, DiagnosticComponent.Browser, DiagnosticEvent.BrowserOpened, operation, request));
            return launch;
        }
        catch (Exception error)
        {
            _diagnostics.Write(run, new(DiagnosticLevel.Warn, DiagnosticComponent.Browser, DiagnosticEvent.BrowserOpenFailed,
                operation, request, DiagnosticEntry.Classify(error)));
            throw;
        }
    }

    private void Record(DiagnosticLevel level, DiagnosticEvent step, Exception? error = null, Stopwatch? elapsed = null) =>
        _diagnostics.Write(_run, new(level, DiagnosticComponent.Worker, step,
            Outcome: error is null ? null : DiagnosticEntry.Classify(error), ElapsedMs: elapsed?.ElapsedMilliseconds));

    public async ValueTask DisposeAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally { await _worker.DisposeAsync().ConfigureAwait(false); }
    }
}
