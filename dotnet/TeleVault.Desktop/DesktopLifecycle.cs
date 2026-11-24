namespace TeleVault.Desktop;

internal interface IDesktopService : IAsyncDisposable
{
    bool UnsafeToRestart { get; }
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync();
}

internal enum DesktopPhase { Stopped, Starting, Started, Stopping, Unsafe, Ending, Exited }

/// <summary>Serializes owner actions. Call from the UI thread; background work never depends on that thread to drain.</summary>
internal sealed class DesktopLifecycle(IDesktopService service) : IAsyncDisposable
{
    private readonly CancellationTokenSource _ending = new();
    private Task _operation = Task.CompletedTask;
    private Task? _shutdown;

    internal event Action? Changed;
    internal DesktopPhase Phase { get; private set; }
    internal string Status { get; private set; } = "Stopped";
    internal bool ControlledFatal { get; private set; }
    internal bool CanStartOrStop => Phase is DesktopPhase.Stopped or DesktopPhase.Started;
    internal bool CanOpenBrowser => Phase == DesktopPhase.Started;
    internal CancellationToken Ending => _ending.Token;

    internal Task<bool> StartAsync() => Phase == DesktopPhase.Stopped
        ? TransitionAsync(DesktopPhase.Starting, "Starting…", () => service.StartAsync(Ending),
            DesktopPhase.Started, "Started", "Could not start. Select Start to retry.")
        : Task.FromResult(false);

    internal Task<bool> StopAsync() => Phase == DesktopPhase.Started
        ? TransitionAsync(DesktopPhase.Stopping, "Stopping…", service.StopAsync,
            DesktopPhase.Stopped, "Stopped. Select Start to make the reader available.", "The service could not stop cleanly.")
        : Task.FromResult(false);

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
        catch (Exception error)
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
                SetPhase(DesktopPhase.Stopped, failure + Reason(error));
            }
            return false;
        }
        if (Phase == DesktopPhase.Ending)
            return false;
        SetPhase(finished, success);
        return true;
    }

    // These exception types carry messages written for the user, such as a missing database or a folder in use.
    private static string Reason(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or InvalidOperationException ? " " + error.Message : "";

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
