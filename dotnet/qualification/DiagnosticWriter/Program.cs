using System.Diagnostics;
using NLog;
using NLog.Config;
using NLog.Targets;
using Serilog;

const int SegmentBytes = 8 * 1024;
const int BudgetBytes = 48 * 1024;
string root = Directory.CreateTempSubdirectory("TeleVault-writer-").FullName;

try
{
    TestBudget("NLog", directory =>
    {
        LogFactory factory = OpenNLog(directory, LogLevel.Trace);
        NLog.Logger logger = factory.GetLogger("Qualification");
        return (message => logger.Trace(message), factory);
    });

    TestBudget("Serilog", directory =>
    {
        Serilog.Core.Logger logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(Path.Combine(directory, "televault-.log"),
                fileSizeLimitBytes: SegmentBytes, rollOnFileSizeLimit: true,
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: null,
                retainedFileTimeLimit: TimeSpan.FromDays(7))
            .CreateLogger();
        return (message => logger.Verbose("{SyntheticRecord}", message), logger);
    });

    await AggregateWriterProbes.TestAsync(root);

    string fatalDirectory = Directory.CreateDirectory(Path.Combine(root, "nlog-fatal")).FullName;
    using (LogFactory factory = OpenNLog(fatalDirectory, LogLevel.Fatal))
    {
        NLog.Logger logger = factory.GetLogger("Qualification");
        foreach (LogLevel level in new[] { LogLevel.Trace, LogLevel.Debug, LogLevel.Info, LogLevel.Warn, LogLevel.Error, LogLevel.Fatal })
            logger.Log(level, "severity=" + level.Name);
    }
    string[] fatalLines = Directory.GetFiles(fatalDirectory, "*.log").SelectMany(File.ReadLines).ToArray();
    Console.WriteLine($"NLog exact FATAL: {fatalLines.Length == 1 && fatalLines[0] == "severity=Fatal"}");
}
finally
{
    Directory.Delete(root, recursive: true);
}

void TestBudget(string name, Func<string, (Action<string> Emit, IDisposable Writer)> open)
{
    string directory = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    string unrelated = Path.Combine(directory, "unrelated.txt");
    File.WriteAllText(unrelated, "synthetic unrelated file");
    string payload = new('x', 2048);
    long peak = 0;
    long firstLaunchBytes = 0;
    long finalBytes = 0;
    int finalFiles = 0;
    var stopwatch = Stopwatch.StartNew();

    for (int launch = 1; launch <= 2; launch++)
    {
        var (emit, writer) = open(directory);
        using (writer)
        {
            for (int record = 0; record < 120; record++)
            {
                emit($"{launch}:{record:D3} {payload}");
                FileInfo[] files = new DirectoryInfo(directory).GetFiles("televault-*.log");
                finalBytes = files.Sum(file => file.Length);
                finalFiles = files.Length;
                peak = Math.Max(peak, finalBytes);
            }
        }
        if (launch == 1)
            firstLaunchBytes = finalBytes;
    }

    bool retainedOldest = Directory.GetFiles(directory, "televault-*.log")
        .SelectMany(File.ReadLines)
        .Any(line => line.Contains("1:000 ", StringComparison.Ordinal));
    Console.WriteLine($"{name} scaled budget {BudgetBytes} B, segment {SegmentBytes} B");
    Console.WriteLine($"  launch 1 {firstLaunchBytes} B, launch 2 {finalBytes} B in {finalFiles} active/rolled files, peak {peak} B");
    Console.WriteLine($"  oldest retained {retainedOldest}, unrelated intact {File.Exists(unrelated)}, elapsed {stopwatch.ElapsedMilliseconds} ms");
    Console.WriteLine($"  Aggregate budget {(finalBytes <= BudgetBytes ? "PASS" : "FAIL")}");
}

static LogFactory OpenNLog(string directory, LogLevel minimum)
{
    var factory = new LogFactory();
    var target = new FileTarget("qualification")
    {
        FileName = Path.Combine(directory, "televault-${date:format=yyyyMMdd:universalTime=true}.log"),
        Layout = "${message}",
        ArchiveSuffixFormat = ".{0:000}",
        ArchiveAboveSize = SegmentBytes,
        MaxArchiveDays = 7,
        MaxArchiveFiles = -1,
        KeepFileOpen = false,
    };
    var configuration = new LoggingConfiguration(factory);
    configuration.AddRule(minimum, LogLevel.Fatal, target);
    factory.Configuration = configuration;
    return factory;
}
