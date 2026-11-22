using TeleVault.Platform;
using TeleVault.Platform.Windows;
using System.ComponentModel;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Threading;
using TeleVault.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
            return 1;
        if (args.Contains("--log-level", StringComparer.Ordinal) || args.Contains("--rebuild-projections", StringComparer.Ordinal))
            WindowsDesktopMessages.AttachParentConsole();
        try
        {
            return Run(args);
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                                      InvalidOperationException or System.Data.Common.DbException or Win32Exception)
        {
            Console.Error.WriteLine(args.Contains("--log-level", StringComparer.Ordinal)
                ? "TeleVault could not read or save the diagnostic level."
                : "The archive operation failed. Check the selected location and make sure TeleVault is stopped.");
            return 1;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int Run(string[] args)
    {
        string profileDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeleVault.NET.Archive1");
        if (args is ["--profile", string profile, ..])
        {
            profileDirectory = profile;
            args = args[2..];
        }

        Guid launch = Guid.NewGuid();
        Guid request = Guid.NewGuid();
        DiagnosticLevel? threshold = null;
        bool control = args is ["--log-level", ..];
        if (control && args.Length != 1)
        {
            if (args.Length != 2 || !DiagnosticPreferences.TryParse(args[1], out var parsed))
                throw new ArgumentException("Use --log-level with TRACE, DEBUG, INFO, WARN, ERROR, or FATAL.");
            threshold = parsed;
        }

        bool offline = args is ["--copy-archive" or "--move-archive", _] or ["--restore-archive" or "--rebuild-projections", _, _];
        string? folder = offline || control ? null : args switch
        {
            [] => null,
            ["--archive-folder", string initialFolder] => initialFolder,
            _ => throw new ArgumentException("Use --archive-folder, --copy-archive, --move-archive, --restore-archive, --rebuild-projections, or --log-level."),
        };
        ResidentRequest? command = offline ? null : new ResidentRequest(
            threshold.HasValue ? ResidentCommand.SetLevel : control ? ResidentCommand.ReadLevel : ResidentCommand.Activate,
            launch, request, threshold.GetValueOrDefault());
        ILocalInstanceHandoff handoff = new WindowsInstanceHandoff();
        using var instance = handoff.Open(command, out DiagnosticLevel? residentLevel);
        if (instance is null)
            return control ? ReportLevel(residentLevel) : 0;

        var preferences = new DiagnosticPreferences(DiagnosticPreferences.DefaultRoot, new WindowsArchiveFiles());
        if (control)
        {
            if (threshold is { } level)
                preferences.Save(level);
            return ReportLevel(preferences.Read());
        }
        using var diagnostics = new DiagnosticLog(preferences, launch);
        diagnostics.WaitForStartup(TimeSpan.FromSeconds(3));
        try
        {
            return RunOwned(args, profileDirectory, folder, instance, diagnostics);
        }
        catch (Exception error)
        {
            diagnostics.Write(new(DiagnosticLevel.Error, DiagnosticComponent.Desktop, DiagnosticEvent.ArchiveCommandFailed,
                Outcome: DiagnosticEntry.Classify(error)));
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int RunOwned(string[] args, string profileDirectory, string? folder, ILocalInstance instance, DiagnosticLog diagnostics)
    {
        var archive = new WindowsArchiveProfile(profileDirectory, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
        if (args is ["--rebuild-projections", string workspace, string account])
        {
            if (!long.TryParse(workspace, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out long workspaceId) ||
                !long.TryParse(account, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out long accountId))
                throw new ArgumentException("Use --rebuild-projections with a workspace and Telegram account ID.");

            archive.RebuildArchiveProjections(workspaceId, accountId);
            Console.WriteLine("Rebuilt the archive conversation and search projections.");
            return 0;
        }
        if (args is ["--copy-archive", string copy])
        {
            Guid operation = Guid.NewGuid();
            diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Storage, DiagnosticEvent.ArchiveCopyStarted, operation));
            archive.CopyArchive(copy, select: false);
            diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Storage, DiagnosticEvent.ArchiveCopyCompleted, operation));
            return 0;
        }
        if (args is ["--move-archive", string moved])
        {
            var move = new MoveDiagnostics(diagnostics);
            try
            {
                archive.MoveArchive(moved, move, CancellationToken.None);
                move.Committed();
            }
            catch (Exception error)
            {
                move.Failed(error);
                throw;
            }
            return 0;
        }
        if (args is ["--restore-archive", string source, string destination])
        {
            Guid operation = Guid.NewGuid();
            diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Storage, DiagnosticEvent.ArchiveRestoreStarted, operation));
            archive.RestoreArchive(source, destination);
            diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Storage, DiagnosticEvent.ArchiveRestoreCompleted, operation));
            return 0;
        }

        var service = new DesktopService(archive, folder, diagnostics, new WindowsBrowserLauncher());
        var lifecycle = new DesktopLifecycle(service, archive, diagnostics);
        DesktopApplication? app = null;
        try
        {
            int exitCode = AppBuilder.Configure(() => app = new DesktopApplication(service, lifecycle, diagnostics,
                    window => instance.Listen(command => HandleRequest(command, window, diagnostics))))
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime([]);
            return lifecycle.ControlledFatal ? 1 : exitCode;
        }
        finally
        {
            if (app?.EndSessionCommitted != true)
            {
                try { lifecycle.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                finally { diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Desktop, DiagnosticEvent.LaunchExited)); }
            }
        }
    }

    private static DiagnosticLevel? HandleRequest(ResidentRequest command, MainWindow window, DiagnosticLog diagnostics)
    {
        bool activate = command.Command == ResidentCommand.Activate;
        diagnostics.WriteHandoff(command.Launch, new(DiagnosticLevel.Info, DiagnosticComponent.Handoff,
            activate ? DiagnosticEvent.ActivationSent : DiagnosticEvent.ControlSent, Request: command.Request));
        DiagnosticLevel? level = command.Command switch
        {
            ResidentCommand.Activate => ActivateWindow(),
            ResidentCommand.ReadLevel => diagnostics.Level,
            ResidentCommand.SetLevel => diagnostics.TrySetLevel(command.Level) ? command.Level : null,
            _ => throw new InvalidDataException("Unknown desktop command."),
        };
        diagnostics.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Handoff,
            activate ? DiagnosticEvent.ActivationAccepted : DiagnosticEvent.ControlAccepted, Request: command.Request,
            Outcome: activate || level.HasValue ? DiagnosticOutcome.Complete : DiagnosticOutcome.Unavailable));
        return level;

        DiagnosticLevel? ActivateWindow()
        {
            Dispatcher.UIThread.Post(() => _ = window.ActivateFromLaunchAsync(command.Request));
            return null;
        }
    }

    private static int ReportLevel(DiagnosticLevel? level)
    {
        if (level is null)
        {
            Console.Error.WriteLine("TeleVault could not save the diagnostic level.");
            return 1;
        }
        Console.WriteLine(DiagnosticPreferences.Name(level.Value));
        return 0;
    }
}
