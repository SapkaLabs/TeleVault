using TeleVault.Worker;

namespace TeleVault.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var worker = new ArchiveWorkerHost();
        try
        {
            using var window = new MainWindow(worker);
            Application.Run(window);
        }
        finally
        {
            worker.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
