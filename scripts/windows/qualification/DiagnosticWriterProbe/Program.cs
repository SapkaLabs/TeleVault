using System.Diagnostics;
using System.Text.Json;
using org.apache.logging.log4j;
using org.apache.logging.log4j.core.appender;
using org.apache.logging.log4j.core.config;
using org.apache.logging.log4j.core.impl;
using org.apache.logging.log4j.layout.template.json;
using org.apache.logging.log4j.status;

if (args.Length != 2 || args[0] is not ("idle" or "startup" or "deny" or "filter" or "pressure" or
    "production" or "restart-first" or "restart-repeat" or "boundary"))
    throw new ArgumentException("Specify a probe scenario and a disposable absolute directory.");

string mode = args[0];
bool restart = mode is "restart-first" or "restart-repeat";
string root = Path.GetFullPath(args[1]);
string marker = Path.Combine(root, "diagnostic-writer-probe.marker");
if (mode == "restart-repeat")
{
    if (!File.Exists(marker) || File.ReadAllText(marker) != "TeleVault synthetic restart probe")
        throw new IOException("Use the same disposable directory created for restart-first.");
}
else
{
    if (Directory.Exists(root))
        throw new IOException("Choose a new directory for the probe.");
    Directory.CreateDirectory(root);
    if (mode == "restart-first")
        File.WriteAllText(marker, "TeleVault synthetic restart probe");
}
long budget = mode == "production" ? 2_000_000_000L : 49_152L;
long segment = mode == "production" ? 16_777_216L : 4_096L;
long archiveBudget = budget - 2 * (segment + 12_288L);
if (mode != "production")
    archiveBudget = 32_768L;
string idleAge = mode == "idle" ? "PT6S" : "P7D";
string configuration = Path.Combine(root, "log4j2.xml");
string active = Path.Combine(root, "active.log");
string unrelated = Path.Combine(root, "unrelated.log");
File.WriteAllText(unrelated, "unrelated");
File.SetLastWriteTimeUtc(unrelated, DateTime.UtcNow.AddDays(-10));
string oldest = Path.Combine(root, "televault.2000-01-01-00-00-00.01.log");
File.WriteAllText(oldest, """{"message":"old-synthetic-evidence"}""");
File.SetLastWriteTimeUtc(oldest, mode == "idle" ? DateTime.UtcNow : DateTime.UtcNow.AddDays(mode == "startup" ? -8 : -1));
if (mode == "startup")
{
    File.WriteAllText(active, """{"message":"prior-launch"}""");
    File.SetLastWriteTimeUtc(active, DateTime.UtcNow.AddDays(-8));
    File.SetCreationTimeUtc(active, DateTime.UtcNow.AddDays(-8));
}
File.WriteAllText(configuration, $$"""
    <Configuration shutdownHook="disable">
      <Appenders>
        <RollingFile name="Probe" fileName="${sys:teleVaultLogDir}/active.log"
                     filePattern="${sys:teleVaultLogDir}/televault.%d{yyyy-MM-dd-HH-mm-ss}{UTC}.%02i.log"
                     immediateFlush="true" ignoreExceptions="false">
          <JsonTemplateLayout eventTemplateUri="classpath:JsonLayout.json"/>
          <Policies>
            <OnStartupTriggeringPolicy/>
            <CronTriggeringPolicy schedule="{{(mode is "production" or "boundary" ? "0 * * * * ?" : "0/2 * * * * ?")}}" evaluateOnStartup="true"/>
            <SizeBasedTriggeringPolicy size="{{segment}}"/>
          </Policies>
          <DefaultRolloverStrategy fileIndex="nomax">
            <Delete basePath="${sys:teleVaultLogDir}" maxDepth="1">
              <SortByModificationTime recentFirst="true"/>
              <IfFileName glob="televault.*.log">
                <IfAny>
                   <IfLastModified age="{{idleAge}}"/>
                   <IfAccumulatedFileSize exceeds="{{archiveBudget}}"/>
                </IfAny>
              </IfFileName>
            </Delete>
          </DefaultRolloverStrategy>
        </RollingFile>
      </Appenders>
      <Loggers><Root level="trace"><AppenderRef ref="Probe"/></Root></Loggers>
    </Configuration>
    """);
java.util.TimeZone.setDefault(java.util.TimeZone.getTimeZone("UTC"));
java.lang.System.setProperty("teleVaultLogDir", root);
java.lang.System.setProperty("log4j2.provider", typeof(Log4jProvider).FullName);
java.lang.Thread.currentThread().setContextClassLoader(((java.lang.Class)typeof(JsonTemplateLayout)).getClassLoader());
var status = new WriterHealth();
StatusLogger.getLogger().registerListener(status);
using var denial = mode == "deny" ? new FileStream(active, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None) : null;
var timing = Stopwatch.StartNew();
var context = Configurator.initialize("Qualification", configuration);
var appender = context.getConfiguration().getAppender("Probe");
if (mode == "deny")
{
    Require(appender is null, "Found appender with an exclusively locked path");
    Require(status.Errors > 0, "No health error");
    Console.WriteLine($"Deny signal count {status.Errors}");
}
else
{
    Require(appender is RollingFileAppender && appender.getLayout() is JsonTemplateLayout, "Unexpected writer or formatter");
    var logger = context.getLogger("TeleVault.Qualification");
    bool excludeOld = mode is not ("filter" or "boundary") && !restart;
    if (mode is "idle" or "startup")
    {
        var ageStart = timing.Elapsed;
        if (mode == "idle")
        {
            Require(File.Exists(oldest), "Evidence expired before the idle measurement");
            File.SetLastWriteTimeUtc(oldest, DateTime.UtcNow);
            logger.info("sparse evidence");
        }
        while (File.Exists(oldest) && timing.Elapsed - ageStart < TimeSpan.FromSeconds(15))
            Thread.Sleep(20);
        Console.WriteLine($"Expired old evidence during {mode} in {(timing.Elapsed - ageStart).TotalMilliseconds:N0} ms");
        if (mode == "startup")
            Require(!Logs().Any(path => TailContains(path, "prior-launch")), "Expired active file survived startup");
    }
    else if (mode == "boundary")
    {
        var before = DateTime.UtcNow;
        logger.info("before-minute-boundary");
        string expectedDay = before.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        while (!Logs().Any(path => Path.GetFileName(path).StartsWith("televault." + expectedDay + "-", StringComparison.Ordinal)
            && TailContains(path, "before-minute-boundary")) && timing.Elapsed < TimeSpan.FromSeconds(73))
            Thread.Sleep(100);
        Require(Logs().Any(path => Path.GetFileName(path).StartsWith("televault." + expectedDay + "-", StringComparison.Ordinal)
            && TailContains(path, "before-minute-boundary")), "The scheduled UTC rollover did not seal the previous period");
        var after = DateTime.UtcNow;
        logger.info("after-minute-boundary");
        Require(TailContains(active, "after-minute-boundary"), "The active segment is missing the new period");
        Console.WriteLine($"Scheduled UTC rollout preserved both periods: {before:O} to {after:O}");
    }
    else if (mode == "filter")
    {
        Level[] levels = [Level.TRACE, Level.DEBUG, Level.INFO, Level.WARN, Level.ERROR, Level.FATAL];
        for (int threshold = 0; threshold < levels.Length; threshold++)
        {
            Configurator.setRootLevel(levels[threshold]);
            for (int level = 0; level < levels.Length; level++)
                logger.log(levels[level], $"threshold-{threshold} event-{level}");
        }
        var rows = new List<string>();
        foreach (string path in Logs())
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            while (reader.ReadLine() is string line)
            {
                using var parsed = JsonDocument.Parse(line);
                rows.Add(parsed.RootElement.GetProperty("message").GetString()!);
            }
        }
        for (int threshold = 0; threshold < levels.Length; threshold++)
            for (int level = 0; level < levels.Length; level++)
                Require(rows.Contains($"threshold-{threshold} event-{level}") == (level >= threshold), "Unexpected threshold behavior");
        Console.WriteLine($"Verified all thresholds with {rows.Count(row => row.StartsWith("threshold-"))} emitted severity records");
    }
    else
    {
        int count = mode == "production" ? 263_000 : restart ? 23 : 450;
        string payload = new('s', mode == "production" ? 8_000 : 397);
        long peak = 0;
        for (int index = 0; index < count; index++)
        {
            logger.trace($"{mode}-event-{index:D6} {payload}");
            if (mode != "production" || index % 32 == 0)
                peak = Math.Max(peak, Bytes());
        }
        Thread.Sleep(500);
        peak = Math.Max(peak, Bytes());
        Console.WriteLine($"Events {count}; peak including active {peak}; after drain {Bytes()}");
        Require(peak <= budget, "Budget exceeded");
        string token = $"{mode}-event-{count - 1:D6}";
        Require(Logs().Any(path => TailContains(path, token)), "Newest evidence missing");
        if (mode == "restart-repeat")
        {
            Require(Logs().Any(path => TailContains(path, "restart-first-event-000022")), "Prior-launch evidence missing");
            Console.WriteLine("Verified prior and current launches share one retention budget");
        }
    }
    if (excludeOld)
        Require(!File.Exists(oldest), "Old evidence still present");
    Require(status.Errors == 0, "Unexpected Log4j errors");
    Require(File.Exists(unrelated), "Unrelated file removed");
}

long stopAt = timing.ElapsedMilliseconds;
Require(context.stop(5, java.util.concurrent.TimeUnit.SECONDS), "Stop failed");
Console.WriteLine($"Stop elapsed {timing.ElapsedMilliseconds - stopAt} ms");

IEnumerable<string> Logs() => System.IO.Directory.EnumerateFiles(root, "*.log").Where(p =>
    Path.GetFileName(p) == "active.log" || Path.GetFileName(p).StartsWith("televault.", StringComparison.Ordinal));
long Bytes() => Logs().Sum(path =>
{
    try { return new FileInfo(path).Length; }
    catch (FileNotFoundException) { return 0L; } // The appender may remove a segment during sampling.
});
static bool TailContains(string path, string token)
{
    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    file.Position = Math.Max(0, file.Length - 32_768);
    using var reader = new StreamReader(file);
    return reader.ReadToEnd().Contains(token, StringComparison.Ordinal);
}
static void Require(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}

sealed class WriterHealth : java.lang.Object, StatusListener
{
    private int _errors;
    public int Errors => Volatile.Read(ref _errors);
    public Level getStatusLevel() => Level.ERROR;
    public void log(StatusData data) => Interlocked.Increment(ref _errors);
    public void close() { }
    public void Dispose() { }
}
