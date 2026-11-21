using System.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

/// <summary>Composes a new worker for each Start. The CLI folder is used on the first successful start.</summary>
internal sealed class DesktopService : IAsyncDisposable
{
    private readonly ArchiveWorkerHost _worker;
    private string? _initialDirectory;

    internal DesktopService(WindowsArchiveProfile archive, string? initialDirectory)
    {
        _initialDirectory = initialDirectory;
        _worker = new ArchiveWorkerHost(services =>
        {
            archive.RegisterArchive(services, _initialDirectory);
            archive.RegisterBrowser(services, Path.Combine(AppContext.BaseDirectory, "reader"));
        });
    }

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        await _worker.StartAsync(cancellationToken).ConfigureAwait(false);
        _initialDirectory = null;
    }

    internal Task StopAsync() => _worker.StopAsync();

    internal async Task OpenBrowserAsync(CancellationToken cancellationToken)
    {
        if (await _worker.MintBrowserLaunchAsync(cancellationToken).ConfigureAwait(false) is not { } launch)
            return;
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Process.Start(new ProcessStartInfo(launch.AbsoluteUri) { UseShellExecute = true });
    }

    public ValueTask DisposeAsync() => _worker.DisposeAsync();
}
