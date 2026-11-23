using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using TeleVault.Diagnostics;
using TeleVault.Platform.Windows;
using TeleVault.Worker;

if (args is not [string scenario, string root] || !Path.IsPathFullyQualified(root) ||
    scenario is not ("thresholds" or "startup" or "idle" or "queue" or "deny" or "production" or "boundary" or "capture"
        or "restart-first" or "restart-repeat"))
    throw new ArgumentException("Pass a named diagnostic scenario and a fresh absolute NTFS directory.");
bool repeat = scenario == "restart-repeat";
if (!repeat && (Directory.Exists(root) || File.Exists(root)))
    throw new ArgumentException("Use a fresh diagnostic test directory.");
string marker = Path.Combine(root, "synthetic-integration-probe-launch");
Guid? priorLaunch = null;
if (repeat)
{
    if (!File.Exists(marker) || !Guid.TryParseExact(File.ReadAllText(marker), "N", out var prior))
        throw new ArgumentException("Use the same root initialized by restart-first.");
    priorLaunch = prior;
}

var preferences = new DiagnosticPreferences(root, new WindowsArchiveFiles());
using var privateFolder = preferences.PinFolder();
string active = Path.Combine(preferences.Folder, "active.log");
string unrelated = Path.Combine(preferences.Folder, "unrelated.log");
if (!repeat)
{
    File.WriteAllText(unrelated, "synthetic unrelated control");
    File.SetLastWriteTimeUtc(unrelated, DateTime.UtcNow.AddDays(-8));
}
DateTime unrelatedTime = File.GetLastWriteTimeUtc(unrelated);
Guid launch = Guid.NewGuid();
Guid run = Guid.NewGuid();
Guid task = Guid.NewGuid();
Guid request = Guid.NewGuid();
var scaled = new LogFilePolicy(4_096, 32_768, LogFilePolicy.WeeklyAge, "0/2 * * * * ?");
var product = typeof(DiagnosticLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
Console.WriteLine($"ProductVersion {product}");

switch (scenario)
{
    case "thresholds":
        using (var log = new DiagnosticLog(preferences, launch, scaled))
        {
            WaitFor(() => Contains(active, DiagnosticEvent.LaunchStarted.ToString()));
            foreach (var threshold in Enum.GetValues<DiagnosticLevel>())
            {
                Require(log.TrySetLevel(threshold) && preferences.Read() == threshold, "Level did not persist");
                foreach (var severity in Enum.GetValues<DiagnosticLevel>())
                    log.Write(run, Entry(severity, (int)threshold));
            }
            Finish(log);
            Require(log.Dropped == 0 && log.Failures == 0, "Normal logging reported errors");
        }
        var rows = ReadRecords().Where(row => Field(row, "event") == nameof(DiagnosticEvent.WorkStarted)).ToArray();
        Require(rows.Length == 21, "Expected exactly 21 accepted severities");
        foreach (var row in rows)
        {
            var severity = Enum.Parse<DiagnosticLevel>(Field(row, "level"), ignoreCase: true);
            Require((int)severity >= int.Parse(Field(row, "attempt")), "The threshold admitted a lower severity");
            Require(Field(row, "launch") == launch.ToString("N") && Field(row, "serviceRun") == run.ToString("N") &&
                Field(row, "operation") == task.ToString("N") && Field(row, "request") == request.ToString("N") &&
                Field(row, "build") == product && Field(row, "timestamp").EndsWith("+00:00", StringComparison.Ordinal),
                "Missing UTC/build/correlation evidence");
        }
        Require(rows.Select(row => (Field(row, "level"), Field(row, "attempt"))).Distinct().Count() == 21,
            "A level was duplicated");
        Console.WriteLine("All six thresholds passed with 21 correlated records");
        break;

    case "startup":
    case "idle":
    {
        string old = Path.Combine(preferences.Folder, "televault.2000-01-01-00-00-00.01.log");
        File.WriteAllText(old, """{"event":"SyntheticExpired"}""");
        bool idle = scenario == "idle";
        if (!idle)
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));
        using var log = new DiagnosticLog(preferences, launch, idle ? scaled with { MaximumAge = "PT6S" } : scaled);
        WaitFor(() => Contains(active, DiagnosticEvent.LaunchStarted.ToString()));
        if (idle)
        {
            Require(File.Exists(old), "Idle fixture disappeared before aging");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow);
        }
        var elapsed = Stopwatch.StartNew();
        WaitFor(() => !File.Exists(old));
        Finish(log);
        Require(log.Dropped == 0 && log.Failures == 0, "Unexpected diagnostic degradation");
        Console.WriteLine($"{scenario} expired old logs in {elapsed.ElapsedMilliseconds} ms including drain");
        break;
    }

    case "queue":
        using (var log = new DiagnosticLog(preferences, launch, scaled))
        {
            WaitFor(() => Contains(active, DiagnosticEvent.LaunchStarted.ToString()));
            for (int index = 0; index < 80_000; index++)
                log.Write(run, Entry(DiagnosticLevel.Trace, index));
            Require(log.Dropped > 0, "Backpressure did not report any dropped records");
            Console.WriteLine($"Overflow dropped {log.Dropped} records before bounded drain");
            Finish(log);
            Require(log.Failures == 0, "Queue overflow was incorrectly reported as a write failure");
            Require(Footprint() <= 49_152, "Scaled footprint exceeded the bound");
        }
        break;

    case "deny":
        using (var log = new DiagnosticLog(preferences, launch, scaled with { Schedule = LogFilePolicy.MinuteSchedule }))
        {
            WaitFor(() => Contains(active, DiagnosticEvent.LaunchStarted.ToString()));
            using (var guard = new FileStream(active, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                guard.Lock(guard.Length, 4_096);
                log.Write(run, Entry(DiagnosticLevel.Error, 7));
                WaitFor(() => log.Failures > 0 && log.Dropped > 0);
            }
            log.Write(run, Entry(DiagnosticLevel.Error, 8));
            Finish(log);
            Require(!ReadRecords().Any(row => row.TryGetProperty("attempt", out var value) && value.GetString() == "7"),
                "An unsuccessful write was reported as recorded");
            Require(ReadRecords().Any(row => row.TryGetProperty("attempt", out var value) && value.GetString() == "8"),
                "The writer did not recover");
            Console.WriteLine($"Native write denial produced {log.Failures} health signals and {log.Dropped} dropped records");
        }
        break;

    case "production":
    case "boundary":
        DirectWriter(scenario == "production");
        break;

    case "capture":
        using (var log = new DiagnosticLog(preferences, launch, scaled with { SegmentBytes = 16_384, ArchiveBytes = 262_144 }))
        {
            WaitFor(() => Contains(active, DiagnosticEvent.LaunchStarted.ToString()));
            int receipt = await SyntheticCapture.RunAsync(root, new WorkerDiagnostics(run, log));
            Finish(log);
            var capture = ReadRecords().ToArray();
            var retry = capture.Single(row => Field(row, "event") == nameof(DiagnosticEvent.TelegramRetry));
            var recovered = capture.Single(row => Field(row, "event") == nameof(DiagnosticEvent.CaptureResumed));
            Require(Field(retry, "operation") == Field(recovered, "operation") &&
                Field(retry, "serviceRun") == run.ToString("N") && Field(recovered, "serviceRun") == run.ToString("N"),
                "Capture retry did not correlate with recovery");
            Require(Field(retry, "outcome") == nameof(DiagnosticOutcome.Io) &&
                Field(recovered, "outcome") == nameof(DiagnosticOutcome.Complete) &&
                Field(retry, "attempt") == "1" && Field(recovered, "attempt") == "2",
                "Capture records lack a safe failure code and retry attempt");
            Require(capture.Any(row => Field(row, "event") == nameof(DiagnosticEvent.CheckpointCommitted) &&
                Field(row, "operation") == Field(recovered, "operation")), "Recovery has no committed checkpoint evidence");
            string[] permitted = ["timestamp", "level", "event", "component", "version", "build", "launch", "sequence",
                "serviceRun", "operation", "request", "outcome", "count", "attempt", "elapsedMs"];
            Require(capture.All(row => row.EnumerateObject().All(field => permitted.Contains(field.Name, StringComparer.Ordinal))),
                "The diagnostic layout included an unexpected field");
            foreach (string path in Segments().Append(active).Where(File.Exists))
            foreach (string canary in SyntheticCapture.Canaries.Append(root))
                Require(!File.ReadAllText(path).Contains(canary, StringComparison.OrdinalIgnoreCase), "A synthetic canary appeared in output");
            Require(log.Dropped == 0 && log.Failures == 0, "Capture logging degraded unexpectedly");
            Console.WriteLine($"Trace excluded all capture canaries. A safe I/O retry led to committed receipt {receipt}.");
        }
        break;

    case "restart-first":
    case "restart-repeat":
        using (var log = new DiagnosticLog(preferences, launch, scaled))
        {
            WaitFor(() => Contains(active, launch.ToString("N")));
            log.Write(run, Entry(DiagnosticLevel.Info, 1));
            Finish(log);
            Require(log.Failures == 0 && log.Dropped == 0, "Restart test reported degradation");
        }
        if (priorLaunch is { } previous)
        {
            var launches = ReadRecords().Select(row => Field(row, "launch")).Distinct().ToArray();
            Require(launches.Length == 2 && launches.Contains(previous.ToString("N")) && launches.Contains(launch.ToString("N")),
                "One of the same-day launches lost its evidence");
            Require(Footprint() <= 49_152, "Same-day restarts exceeded the scaled budget");
            Console.WriteLine($"Retained both launches in a shared namespace totaling {Footprint()} B");
        }
        else
        {
            File.WriteAllText(marker, launch.ToString("N"));
        }
        break;
}

Require(File.ReadAllText(unrelated) == "synthetic unrelated control" && File.GetLastWriteTimeUtc(unrelated) == unrelatedTime,
    "An unrelated file changed");
return 0;

DiagnosticEntry Entry(DiagnosticLevel severity, int attempt) => new(severity, DiagnosticComponent.ArchiveWork,
    DiagnosticEvent.WorkStarted, task, request, DiagnosticOutcome.Complete, Count: 12_288, Attempt: attempt, ElapsedMs: 1_000);

void DirectWriter(bool production)
{
    int failures = 0;
    var clock = Stopwatch.StartNew();
    long peak = 0;
    using (var writer = new DiagnosticFileWriter(preferences.Folder, LogFilePolicy.Production,
               () => Interlocked.Increment(ref failures)))
    {
        if (!production)
        {
            DateTimeOffset before = DateTimeOffset.UtcNow;
            Write(writer, 1);
            string day = before.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            WaitFor(() => Segments().Any(path => Path.GetFileName(path).StartsWith($"televault.{day}-", StringComparison.Ordinal)
                && Contains(path, request.ToString("N"))), 75);
            Thread.Sleep(TimeSpan.FromSeconds(1));
            DateTimeOffset after = DateTimeOffset.UtcNow;
            Write(writer, 2);
            Require(Contains(active, request.ToString("N")), "New UTC segment lacks the new record");
            Console.WriteLine($"UTC rollover {before:O} to {after:O}");
        }
        else
        {
            const int records = 6_000_000;
            for (int index = 1; index <= records; index++)
            {
                Write(writer, index);
                if (index % 512 == 0)
                    peak = Math.Max(peak, Footprint());
            }
            peak = Math.Max(peak, Footprint());
            Require(peak is > 1_900_000_000 and <= LogFilePolicy.ProductionBudgetBytes,
                "Production run did not exercise and stay within the budget");
            Console.WriteLine($"Production peak {peak} B incl. active from {records} records in {clock.ElapsedMilliseconds} ms");
        }
    }
    Require(failures == 0, "Unexpected direct writer health signal");
    if (production)
    {
        Require(!Segments().Append(active).Where(File.Exists).Select(path => File.ReadLines(path).FirstOrDefault())
            .Any(line => line is not null && line.Contains("\"sequence\":\"1\"", StringComparison.Ordinal)),
            "Oldest record survived after sustained production pressure");
        Require(Segments().Append(active).Any(path => Contains(path, "\"sequence\":\"6000000\"")),
            "The latest record did not survive production pressure");
        Console.WriteLine($"Production after drain {Footprint()} B");
    }
}

void Write(DiagnosticFileWriter writer, int record) =>
    writer.Write(new DiagnosticLog.Record(DateTimeOffset.UtcNow, launch, record, run, Entry(DiagnosticLevel.Trace, record)),
        "1.0.0.0", product);

void Finish(DiagnosticLog log)
{
    var clock = Stopwatch.StartNew();
    Require(log.Finish(TimeSpan.FromSeconds(1)), "Writer did not finish within its shutdown budget");
    Console.WriteLine($"Drain completed in {clock.ElapsedMilliseconds} ms");
}

IEnumerable<string> Segments() => Directory.EnumerateFiles(preferences.Folder, "televault.*.log");
long Footprint() => Segments().Append(active).Sum(path =>
{
    try { return new FileInfo(path).Length; }
    catch (FileNotFoundException) { return 0L; } // The appender may delete a segment during sampling.
});
IEnumerable<JsonElement> ReadRecords()
{
    foreach (string path in Segments().Append(active).Where(File.Exists))
    foreach (string line in File.ReadLines(path))
    {
        using var record = JsonDocument.Parse(line);
        yield return record.RootElement.Clone();
    }
}

static string Field(JsonElement row, string name) => row.GetProperty(name).GetString()!;
static bool Contains(string path, string marker)
{
    try
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        file.Position = Math.Max(0, file.Length - 32_768);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd().Contains(marker, StringComparison.Ordinal);
    }
    catch (FileNotFoundException) { return false; }
}
static void WaitFor(Func<bool> ready, int seconds = 15)
{
    var clock = Stopwatch.StartNew();
    while (!ready())
    {
        Require(clock.Elapsed < TimeSpan.FromSeconds(seconds), "Timed out waiting for a diagnostic observation");
        Thread.Sleep(20);
    }
}
static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
