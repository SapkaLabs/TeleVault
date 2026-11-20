using System.Diagnostics;
using MMP.RollingFiles;
using TSLAppLogger;
using Tsl = TSLAppLogger.Logger;

internal static class AggregateWriterProbes
{
    public static async Task TestAsync(string root)
    {
        await TestRollingFilesAsync(Path.Combine(root, "rollingfiles"));
        await TestTslAsync(Path.Combine(root, "tsl"));
    }

    private static async Task TestRollingFilesAsync(string directory)
    {
        const int segment = 8192;
        const int budget = 49152;
        var policy = new FilesManagerPolicy(
            Directory: directory, FileNameTemplate: "televault",
            Interval: RollingInterval.Daily, MaxBytesPerFile: segment,
            TotalSizeCapBytes: budget - segment, RetentionDays: 7, CleanRollOnStartup: true);
        long peak = 0;
        for (int launch = 1; launch <= 2; launch++)
        {
            using var writer = new FilesManager(policy);
            for (int record = 0; record < 50; record++)
            {
                writer.AppendLine($"{launch}:{record:D3} " + new string('x', 1000));
                peak = Math.Max(peak, Measure(directory));
            }
        }
        long retained = Measure(directory);
        bool oldest = Logs(directory).Any(file => File.ReadLines(file.FullName).Any(line => line.StartsWith("1:000 ")));
        Console.WriteLine($"MMP.RollingFiles 1.0.0 cap {budget} B (segment reserve {segment} B), peak observed {peak} B, settled {retained} B, oldest retained {oldest}");

        string age = directory + "-age";
        Directory.CreateDirectory(age);
        using var idle = new FilesManager(policy with { Directory = age });
        idle.AppendLine("synthetic active");
        string expired = Path.Combine(age, $"televault-{DateTime.UtcNow.AddDays(-8):yyyy-MM-dd}.2.log");
        File.WriteAllText(expired, "synthetic expired");
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-8));
        await Task.Delay(TimeSpan.FromSeconds(3));
        Console.WriteLine($"MMP.RollingFiles expired segment during no-write idle: {File.Exists(expired)} still present");
        idle.RollNow();
        var cleanup = Stopwatch.StartNew();
        while (File.Exists(expired) && cleanup.Elapsed < TimeSpan.FromSeconds(3))
            await Task.Delay(10);
        Console.WriteLine($"MMP.RollingFiles expired segment after explicit roll: {File.Exists(expired)} still present after {cleanup.ElapsedMilliseconds} ms");
    }

    private static async Task TestTslAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        const long scaledBudget = 2 * 1024 * 1024;
        string traceLine = new('x', 1200);
        var settings = new LoggerConfiguration
        {
            LogRootDirectory = directory,
            EnableConsoleLogging = false,
            MinimumLogLevel = TSLAppLogger.LogLevel.TRACE,
            MaxFileSizeMB = 1,
            TotalSizeCapMB = 2,
            RetentionDays = 7,
            ArchiveEnabled = false,
            SelfHealthIntervalSeconds = 1,
        };
        DateTime clock = DateTime.UtcNow;
        Tsl.Clock = () => clock;
        try
        {
            long peak = 0;
            for (int launch = 1; launch <= 2; launch++)
            {
                Tsl.Configure(settings);
                for (int group = 0; group < 12; group++)
                {
                    for (int record = 0; record < 250; record++)
                        Tsl.LogTrace($"{launch}:{group:D2}:{record:D3} {traceLine}");
                    await Task.Delay(50);
                    peak = Math.Max(peak, Measure(directory));
                }
                var shutdown = Stopwatch.StartNew();
                Tsl.Shutdown();
                Console.WriteLine($"TSLAppLogger launch {launch} shutdown {shutdown.ElapsedMilliseconds} ms, diagnostic bytes after drain {Measure(directory)}");
            }

            long retained = Measure(directory);
            var oldFiles = Logs(directory).Where(file => file.Name.StartsWith("applog_")).ToArray();
            Tsl.Configure(settings);
            Tsl.LogTrace("synthetic start of idle");
            await Task.Delay(1500);
            clock = clock.AddDays(8);
            await Task.Delay(3500);
            int remaining = oldFiles.Count(file => File.Exists(file.FullName));
            Console.WriteLine($"TSLAppLogger 3.5.5 cap {scaledBudget} B, peak observed {peak} B, settled {retained} B.");
            Console.WriteLine($"TSLAppLogger synthetic clock +8 days with no application logs: {remaining}/{oldFiles.Length} old segments remain.");
        }
        finally
        {
            Tsl.Shutdown();
            Tsl.ResetClock();
        }
    }

    private static IEnumerable<FileInfo> Logs(string directory) =>
        new DirectoryInfo(directory).EnumerateFiles("*.log", SearchOption.AllDirectories);

    private static long Measure(string directory) =>
        Logs(directory).Sum(file => file.Exists ? file.Length : 0);
}
