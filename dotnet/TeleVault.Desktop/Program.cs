using TeleVault.Worker;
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
                                      InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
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

        string? folder = args switch
        {
            [] => null,
            ["--archive-folder", string initialFolder] => initialFolder,
            _ => throw new ArgumentException("Use --archive-folder, --copy-archive, --move-archive, or --restore-archive."),
        };

        ApplicationConfiguration.Initialize();
        var worker = new ArchiveWorkerHost(services =>
        {
            archive.RegisterArchive(services, folder);
            archive.RegisterBrowser(services, Path.Combine(AppContext.BaseDirectory, "reader"));
        });
        try
        {
            using var window = new MainWindow(worker);
            Application.Run(window);
            return 0;
        }
        finally
        {
            worker.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
