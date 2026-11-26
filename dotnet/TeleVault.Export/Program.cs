using System.Runtime.Versioning;
using System.Text;
using TeleVault.Platform.Windows;
using TeleVault.Worker.Storage;

namespace TeleVault.Export;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(NativeChatExport.Usage);
            return 0;
        }
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("This native TeleVault export tool runs on Windows.");
            return 1;
        }
        using var cancelled = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, signal) =>
        {
            signal.Cancel = true;
            cancelled.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            string output = await ExportAsync(args, cancelled.Token);
            Console.WriteLine(output);
            return 0;
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested)
        {
            Console.Error.WriteLine("Export canceled.");
            return 130;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException
                                            or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(error.Message);
            return error is ArgumentException ? 2 : 1;
        }
        finally { Console.CancelKeyPress -= onCancel; }
    }

    [SupportedOSPlatform("windows")]
    private static Task<string> ExportAsync(string[] args, CancellationToken cancellation) =>
        NativeChatExport.RunAsync(args, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease(),
            () => ReadPassword(cancellation), cancellation);

    private static string ReadPassword(CancellationToken cancellation)
    {
        if (Console.IsInputRedirected)
            throw new InvalidOperationException("Run export in a terminal to enter the administrator password privately.");
        Console.Error.Write("TeleVault administrator password: ");
        var input = new StringBuilder();
        try
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!Console.KeyAvailable)
                {
                    cancellation.WaitHandle.WaitOne(50);
                    continue;
                }
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    return input.ToString();
                if (key.Key == ConsoleKey.Backspace && input.Length > 0)
                    input.Length--;
                else if (!char.IsControl(key.KeyChar))
                {
                    if (input.Length >= 256)
                        throw new ArgumentException("The administrator password is longer than 256 characters.");
                    input.Append(key.KeyChar);
                }
            }
        }
        finally
        {
            input.Clear();
            Console.Error.WriteLine();
        }
    }
}
