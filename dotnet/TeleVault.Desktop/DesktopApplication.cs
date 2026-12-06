using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using TeleVault.Diagnostics;
using TeleVault.Platform.Windows;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class DesktopApplication(DesktopService service, DesktopLifecycle lifecycle, DiagnosticLog diagnostics,
    DataDirectory data, Action<MainWindow> listen) : Avalonia.Application
{
    private static readonly TimeSpan EndSessionBudget = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DiagnosticDrainBudget = TimeSpan.FromSeconds(1);
    private readonly WindowsDesktopMessages _messages = new();
    private MainWindow? _mainWindow;
    internal bool EndSessionCommitted { get; private set; }

    internal void Run()
    {
        // The classic lifetime closes windows during WM_QUERYENDSESSION. Windows can still cancel
        // that query, so let the native handlers wait for a committed WM_ENDSESSION instead.
        AppBuilder.Configure(() => this).UsePlatformDetect().SetupWithoutStarting();
        MainWindow window = _mainWindow ?? throw new InvalidOperationException("The desktop window was not initialized.");
        using var exit = new CancellationTokenSource();
        window.Closed += (_, _) => exit.Cancel();
        window.Show();
        Dispatcher.UIThread.MainLoop(exit.Token);
        Dispatcher.UIThread.InvokeShutdown();
    }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        using var iconBytes = AssetLoader.Open(new Uri("avares://TeleVault/televault.ico"));
        var icon = new WindowIcon(iconBytes);
        var window = new MainWindow(service, lifecycle, diagnostics, data, icon,
            (open, exit) => new AvaloniaTrayIcon(true, this, icon, open, exit), WatchEndSession);
        _mainWindow = window;
        _messages.Ending += () => EndSession(window);
        listen(window);
        base.OnFrameworkInitializationCompleted();
    }

    private void WatchEndSession(Window window) => Win32Properties.AddWndProcHookCallback(window,
        (nint _, uint message, nint parameter, nint _, ref bool handled) =>
        {
            handled = _messages.Handle((int)message, parameter, out nint result);
            return result;
        });

    private void EndSession(MainWindow window)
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
        Dispatcher.UIThread.Post(window.Close);
    }

    private void Record(DiagnosticLevel level, DiagnosticEvent step, DiagnosticOutcome? outcome = null) =>
        diagnostics.Write(new(level, DiagnosticComponent.Desktop, step, Outcome: outcome));
}
