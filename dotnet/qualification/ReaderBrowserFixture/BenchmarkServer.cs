using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TeleVault.Worker;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    private static async Task ServeBenchmarkAsync(ArchiveWorkerHost host, string database)
    {
        var launch = await MintBenchmarkLaunchAsync(host);
        using var process = Process.GetCurrentProcess();
        using var reader = OpenBenchmarkDatabase(database, SqliteOpenMode.ReadOnly);
        while (await Console.In.ReadLineAsync() is { } command)
        {
            switch (command)
            {
                case "open":
                    launch = await MintBenchmarkLaunchAsync(host);
                    break;
                case "memory":
                    process.Refresh();
                    Console.WriteLine($"TV_MEMORY {process.WorkingSet64} {process.PrivateMemorySize64} {GC.GetTotalAllocatedBytes()}");
                    break;
                case "exit":
                    return;
#if !MVP_BASELINE
                case string approval when approval.StartsWith("approve ", StringComparison.Ordinal):
                    bool approved = await host.TryApproveBrowserLaunchAsync(launch, command["approve ".Length..]);
                    Console.WriteLine(approved ? "TV_APPROVED" : "TV_DENIED");
                    break;
#endif
                default:
                    throw new InvalidOperationException("Unexpected benchmark command.");
            }
        }
    }

    private static async Task<Uri> MintBenchmarkLaunchAsync(ArchiveWorkerHost host)
    {
        var launch = await host.MintBrowserLaunchAsync() ?? throw new InvalidOperationException("The synthetic reader did not start.");
        Console.WriteLine("TV_READER " + JsonSerializer.Serialize(new { url = launch.AbsoluteUri }));
        return launch;
    }
}
