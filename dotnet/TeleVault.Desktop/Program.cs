using TeleVault.Platform;
using TeleVault.Platform.Windows;
using System.ComponentModel;
using System.Runtime.Versioning;
using Avalonia.Threading;
using TeleVault.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Assistant;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

internal static class Program
{
    private const string Usage =
        "Start TeleVault without parameters to use the default data folder, or with --data-dir <folder>.";

    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            return 1;
        if (args is ["--archive-mcp"])
            return ArchiveMcpTransport.RunStdioAsync(Console.OpenStandardInput(), Console.OpenStandardOutput()).GetAwaiter().GetResult();
        try
        {
            return Run(args);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or
                                      UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            WindowsDesktopMessages.ShowError("TeleVault could not start", error.Message);
            return error is ArgumentException ? 2 : 1;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int Run(string[] args)
    {
        string root = args switch
        {
            [] => DataDirectory.DefaultRoot,
            ["--data-dir", string folder] => folder,
            _ => throw new ArgumentException(Usage),
        };

        Guid launch = Guid.NewGuid();
        ILocalInstanceHandoff handoff = new WindowsInstanceHandoff();
        using var instance = handoff.Open(new ResidentRequest(ResidentCommand.Activate, launch, Guid.NewGuid()), out _);
        if (instance is null)
            return 0;

        var data = DataDirectory.Open(root);
        using var diagnostics = new DiagnosticLog(new DiagnosticPreferences(data), launch);
        diagnostics.WaitForStartup(TimeSpan.FromSeconds(3));
        try
        {
            return RunOwned(data, instance, diagnostics);
        }
        catch (Exception error)
        {
            diagnostics.Write(new(DiagnosticLevel.Error, DiagnosticComponent.Desktop, DiagnosticEvent.StartupFailed,
                Outcome: DiagnosticEntry.Classify(error)));
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int RunOwned(DataDirectory data, ILocalInstance instance, DiagnosticLog diagnostics)
    {
        var archive = new LocalArchive(data, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        var service = new DesktopService(archive, diagnostics, new WindowsBrowserLauncher(),
            WindowsViewerCertificateTrust.TrustCurrentUser, new WindowsArchiveDesktopShell());
        var lifecycle = new DesktopLifecycle(service);
        var app = new DesktopApplication(service, lifecycle, diagnostics, data.Root,
            window => instance.Listen(command => HandleRequest(command, window, diagnostics)));
        try
        {
            app.Run();
            return lifecycle.ControlledFatal ? 1 : 0;
        }
        finally
        {
            if (!app.EndSessionCommitted)
            {
                try { lifecycle.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                finally { diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Desktop, DiagnosticEvent.LaunchExited)); }
            }
        }
    }

    private static DiagnosticLevel? HandleRequest(ResidentRequest command, MainWindow window, DiagnosticLog diagnostics)
    {
        diagnostics.WriteHandoff(command.Launch, new(DiagnosticLevel.Info, DiagnosticComponent.Handoff,
            DiagnosticEvent.ActivationSent, Request: command.Request));
        Dispatcher.UIThread.Post(() => _ = window.ActivateFromLaunchAsync(command.Request));
        diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Handoff, DiagnosticEvent.ActivationAccepted,
            Request: command.Request, Outcome: DiagnosticOutcome.Complete));
        return null;
    }
}
