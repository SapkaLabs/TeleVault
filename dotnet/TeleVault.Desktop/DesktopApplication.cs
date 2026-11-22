using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using TeleVault.Diagnostics;
using TeleVault.Platform.Windows;
using TeleVault.Worker;

namespace TeleVault.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class DesktopApplication(DesktopService service, DesktopLifecycle lifecycle, DiagnosticLog diagnostics,
    Action<MainWindow> listen) : Avalonia.Application
{
    private static readonly TimeSpan EndSessionBudget = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DiagnosticDrainBudget = TimeSpan.FromSeconds(1);
    private readonly WindowsDesktopMessages _messages = new();
    internal bool EndSessionCommitted { get; private set; }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        using var iconBytes = AssetLoader.Open(new Uri("avares://TeleVault/televault.ico"));
        var icon = new WindowIcon(iconBytes);
        var window = new MainWindow(service, lifecycle, diagnostics, icon,
            (open, exit) => new AvaloniaTrayIcon(true, this, icon, open, exit), WatchEndSession);
        desktop.MainWindow = window;
        _messages.Ending += () => EndSession(desktop);
        listen(window);
        base.OnFrameworkInitializationCompleted();
    }

    private void WatchEndSession(Window window) => Win32Properties.AddWndProcHookCallback(window,
        (nint _, uint message, nint parameter, nint _, ref bool handled) =>
        {
            handled = _messages.Handle((int)message, parameter, out nint result);
            return result;
        });

    private void EndSession(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (EndSessionCommitted)
            return;
        EndSessionCommitted = true;
        Record(DiagnosticLevel.Info, DiagnosticEvent.EndSessionStarted);
        Task drain = lifecycle.EndSessionAsync();
        try
        {
            if (drain.Wait(EndSessionBudget - DiagnosticDrainBudget))
                Record(DiagnosticLevel.Info, DiagnosticEvent.EndSessionDrained);
            else
                Record(DiagnosticLevel.Warn, DiagnosticEvent.EndSessionTimedOut);
        }
        catch (AggregateException error) when (error.Flatten().InnerExceptions.All(fault => fault is OperationCanceledException))
        {
            Record(DiagnosticLevel.Info, DiagnosticEvent.EndSessionDrained, DiagnosticOutcome.Canceled);
        }
        catch (AggregateException)
        {
            Record(DiagnosticLevel.Error, DiagnosticEvent.ShutdownFailed);
        }
        diagnostics.Finish(DiagnosticDrainBudget);
        Dispatcher.UIThread.Post(() => desktop.Shutdown());
    }

    private void Record(DiagnosticLevel level, DiagnosticEvent step, DiagnosticOutcome? outcome = null) =>
        diagnostics.Write(new(level, DiagnosticComponent.Desktop, step, Outcome: outcome));
}
