using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TeleVault.Platform;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker;

/// <summary>Owns one Generic Host per archive worker run.</summary>
public sealed class ArchiveWorkerHost(Action<IServiceCollection>? registerModules = null) : IAsyncDisposable
{
    internal static ArchiveWorkerHost ForArchive(LocalArchive archive, string assetDirectory,
        Func<WorkerDiagnostics> diagnostics, IArchiveDesktopShell? shell = null) => new(services =>
    {
        services.AddSingleton(diagnostics());
        archive.RegisterArchive(services);
        archive.RegisterBrowser(services, assetDirectory, shell);
    });

    private readonly SemaphoreSlim _transition = new(1);
    private IHost? _runningHost;
    private bool _disposed;
    private Exception? _shutdownFailure;
    internal bool ShutdownFailed => _shutdownFailure is not null;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shutdownFailure is not null)
                throw new InvalidOperationException("The previous worker run did not close cleanly.", _shutdownFailure);
            if (_runningHost is not null)
                return;

            HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new());
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<IHostLifetime, ExplicitHostLifetime>();
            registerModules?.Invoke(builder.Services);
            IHost host = builder.Build();

            try
            {
                await host.StartAsync(cancellationToken).ConfigureAwait(false);
                _runningHost = host;
            }
            catch (Exception startFailure)
            {
                try
                {
                    await StopAndDisposeAsync(host).ConfigureAwait(false);
                }
                catch (Exception shutdownFailure)
                {
                    _shutdownFailure = shutdownFailure;
                    throw new AggregateException(startFailure, shutdownFailure);
                }

                throw;
            }
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task StopAsync()
    {
        await _transition.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCurrentRunAsync().ConfigureAwait(false);
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task<Uri?> MintBrowserLaunchAsync(CancellationToken cancellationToken = default)
    {
        await _transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _runningHost?.Services.GetService<BrowserWorker>()?.MintLaunch();
        }
        finally
        {
            _transition.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _transition.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            await StopCurrentRunAsync().ConfigureAwait(false);
        }
        finally
        {
            _transition.Release();
        }
    }

    private async Task StopCurrentRunAsync()
    {
        if (_runningHost is not { } host)
            return;

        _runningHost = null;
        try
        {
            await StopAndDisposeAsync(host).ConfigureAwait(false);
        }
        catch (Exception shutdownFailure)
        {
            _shutdownFailure = shutdownFailure;
            throw;
        }
    }

    private static async Task StopAndDisposeAsync(IHost host)
    {
        var diagnostics = host.Services.GetService<WorkerDiagnostics>();
        try
        {
            await host.StopAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            diagnostics?.TeardownFailed(DiagnosticPhase.StopHost, error);
            throw;
        }
        finally
        {
            try
            {
                if (host is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else
                    host.Dispose();
            }
            catch (Exception error)
            {
                diagnostics?.TeardownFailed(DiagnosticPhase.DisposeHost, error);
                throw;
            }
        }
    }

    // The caller owns the process lifetime. Generic Host owns a single run.
    private sealed class ExplicitHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
