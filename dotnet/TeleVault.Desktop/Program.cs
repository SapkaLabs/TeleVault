using System.ComponentModel;
using TeleVault.Worker.Storage;

namespace TeleVault.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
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
                                      InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or Win32Exception)
        {
            Console.Error.WriteLine("The archive operation failed. Check the selected location and make sure TeleVault is stopped.");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string profileDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeleVault.NET");
        if (args is ["--profile", string profile, ..])
        {
            profileDirectory = profile;
            args = args[2..];
        }

        var archive = new WindowsArchiveProfile(profileDirectory);
        bool offline = args is ["--copy-archive" or "--move-archive", _] or ["--restore-archive", _, _];
        string? folder = offline ? null : args switch
        {
            [] => null,
            ["--archive-folder", string initialFolder] => initialFolder,
            _ => throw new ArgumentException("Use --archive-folder, --copy-archive, --move-archive, or --restore-archive."),
        };
        using var instance = DesktopInstance.Open(profileDirectory, activateExisting: !offline);
        if (instance is null)
            return 0;

        if (args is ["--copy-archive", string copy])
        {
            archive.CopyArchive(copy, select: false);
            return 0;
        }
        if (args is ["--move-archive", string moved])
        {
            archive.CopyArchive(moved, select: true);
            return 0;
        }
        if (args is ["--restore-archive", string source, string destination])
        {
            archive.RestoreArchive(source, destination);
            return 0;
        }

        ApplicationConfiguration.Initialize();
        var service = new DesktopService(archive, folder);
        using var window = new MainWindow(service, archive);
        try
        {
            _ = window.Handle;
            instance.Listen(() => window.BeginInvoke(() => _ = window.ActivateFromLaunchAsync()));
            Application.Run(window);
            return 0;
        }
        finally
        {
            if (!window.EndSessionCommitted)
                service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
