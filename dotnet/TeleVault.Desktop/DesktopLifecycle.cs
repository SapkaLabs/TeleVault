using TeleVault.Platform;
using TeleVault.Diagnostics;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

internal interface IDesktopService : IAsyncDisposable
{
    bool UnsafeToRestart { get; }
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync();
}

internal enum DesktopPhase { Stopped, Starting, Started, Stopping, Moving, Unsafe, Ending, Exited }

/// <summary>Serializes owner actions. Call from the UI thread; background work never depends on that thread to drain.</summary>
internal sealed class DesktopLifecycle(IDesktopService service, IArchiveLocation archive, DiagnosticLog? diagnostics = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _ending = new();
    private Task _operation = Task.CompletedTask;
    private Task? _shutdown;

    internal event Action? Changed;
    internal DesktopPhase Phase { get; private set; }
    internal string Status { get; private set; } = "Stopped";
    internal string? SelectedFolder { get; private set; }
    internal bool ControlledFatal { get; private set; }
    internal bool CanStartOrStop => Phase is DesktopPhase.Stopped or DesktopPhase.Started;
    internal bool CanOpenBrowser => Phase == DesktopPhase.Started;
    internal bool CanChangeFolder => CanStartOrStop && SelectedFolder is not null;
    internal CancellationToken Ending => _ending.Token;

    internal Task<bool> StartAsync() => Phase == DesktopPhase.Stopped
        ? TransitionAsync(DesktopPhase.Starting, "Starting…", () => service.StartAsync(Ending),
            DesktopPhase.Started, "Started", "Could not start. Check the archive location and select Start to retry.")
        : Task.FromResult(false);

    internal Task<bool> StopAsync() => Phase == DesktopPhase.Started
        ? TransitionAsync(DesktopPhase.Stopping, "Stopping…", service.StopAsync,
            DesktopPhase.Stopped, "Stopped. Select Start to make the reader available.", "The service could not stop cleanly.")
        : Task.FromResult(false);

    internal Task<bool> MoveAsync(string destination, IProgress<ArchiveMovePhase> progress)
    {
        if (!CanChangeFolder)
            return Task.FromResult(false);
        bool running = CanOpenBrowser;
        return TransitionAsync(DesktopPhase.Moving, "Moving archive…", async () =>
        {
            if (running)
                await service.StopAsync().ConfigureAwait(false);
            Ending.ThrowIfCancellationRequested();
            var move = diagnostics is null ? null : new MoveDiagnostics(diagnostics, progress);
            try
            {
                archive.MoveArchive(destination, move ?? progress, Ending);
                move?.Committed();
            }
            catch (Exception error)
            {
                move?.Failed(error);
                throw;
            }
        }, DesktopPhase.Stopped, "Archive moved. Select Start to resume.",
            "The archive move failed. Check the active folder and destination in Settings.");
    }

    internal Task EndSessionAsync()
    {
        if (_shutdown is not null)
            return _shutdown;
        Task operation = _operation;
        SetPhase(DesktopPhase.Ending, "Stopping…");
        _shutdown = Task.Run(async () =>
        {
            try
            {
                await _ending.CancelAsync().ConfigureAwait(false);
                await operation.ConfigureAwait(false);
            }
            finally
            {
                await service.DisposeAsync().ConfigureAwait(false);
            }
        });
        return _shutdown;
    }

    internal async Task<bool> ExitAsync()
    {
        if (Phase is not (DesktopPhase.Stopped or DesktopPhase.Started or DesktopPhase.Unsafe))
            return false;
        if (Phase == DesktopPhase.Started)
            await StopAsync();
        if (Phase is not (DesktopPhase.Stopped or DesktopPhase.Unsafe))
            return false;
        SetPhase(DesktopPhase.Exited, Status);
        return true;
    }

    private async Task<bool> TransitionAsync(DesktopPhase phase, string status, Func<Task> work,
        DesktopPhase finished, string success, string failure)
    {
        SetPhase(phase, status);
        _operation = Task.Run(work);
        try
        {
            await _operation;
        }
        catch (Exception)
        {
            if (Phase == DesktopPhase.Ending)
                return false;
            if (service.UnsafeToRestart)
            {
                ControlledFatal = true;
                SetPhase(DesktopPhase.Unsafe, failure + " Exit and reopen TeleVault before retrying.");
            }
            else
            {
                RefreshFolder();
                SetPhase(DesktopPhase.Stopped, failure);
            }
            return false;
        }
        if (Phase == DesktopPhase.Ending)
            return false;
        RefreshFolder();
        SetPhase(finished, success);
        return true;
    }

    private void RefreshFolder()
    {
        try { SelectedFolder = archive.SelectedDirectory; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            SelectedFolder = null;
        }
    }

    private void SetPhase(DesktopPhase phase, string status)
    {
        Phase = phase;
        Status = status;
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_shutdown is null)
                await service.DisposeAsync().ConfigureAwait(false);
            else
                await _shutdown.ConfigureAwait(false);
        }
        finally
        {
            _ending.Dispose();
        }
    }
}
