using TeleVault.Platform;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TeleVault.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

/// <summary>Composes a new worker for each Start. The CLI folder is used on the first successful start.</summary>
internal sealed class DesktopService : IAsyncDisposable
{
    private readonly ArchiveWorkerHost _worker;
    private readonly DiagnosticLog _diagnostics;
    private readonly IBrowserLauncher _browser;
    private string? _initialDirectory;
    private Guid _run;

    internal DesktopService(WindowsArchiveProfile archive, string? initialDirectory, DiagnosticLog diagnostics,
        IBrowserLauncher browser)
    {
        _diagnostics = diagnostics;
        _browser = browser;
        _initialDirectory = initialDirectory;
        _worker = new ArchiveWorkerHost(services =>
        {
            services.AddSingleton(new WorkerDiagnostics(_run, _diagnostics));
            archive.RegisterArchive(services, _initialDirectory);
            archive.RegisterBrowser(services, Path.Combine(AppContext.BaseDirectory, "reader"));
        });
    }

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        _run = Guid.NewGuid();
        var elapsed = Stopwatch.StartNew();
        Record(DiagnosticLevel.Info, DiagnosticEvent.WorkerStarting);
        try
        {
            await _worker.StartAsync(cancellationToken).ConfigureAwait(false);
            _initialDirectory = null;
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

    internal bool UnsafeToRestart => _worker.ShutdownFailed;

    internal async Task StopAsync()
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

    internal async Task OpenBrowserAsync(CancellationToken cancellationToken, Guid request)
    {
        Guid run = _run;
        Guid operation = Guid.NewGuid();
        try
        {
            if (await _worker.MintBrowserLaunchAsync(cancellationToken).ConfigureAwait(false) is not { } launch)
                return;
            cancellationToken.ThrowIfCancellationRequested();
            _browser.Open(launch);
            _diagnostics.Write(run, new(DiagnosticLevel.Info, DiagnosticComponent.Browser, DiagnosticEvent.BrowserOpened, operation, request));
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
