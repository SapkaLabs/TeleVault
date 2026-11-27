using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Diagnostics;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class DiagnosticLogTests
{
    private static readonly TimeSpan Drain = TimeSpan.FromSeconds(10);

    [TestMethod]
    public void RecordsCarryLevelEventAndCorrelation()
    {
        using var fixture = new Fixture();
        Guid launch = Guid.NewGuid();
        Guid run = Guid.NewGuid();
        Guid operation = Guid.NewGuid();
        using (var log = fixture.Open(launch))
        {
            log.Write(run, new(DiagnosticLevel.Warn, DiagnosticComponent.Telegram, DiagnosticEvent.TelegramRetry,
                operation, Outcome: DiagnosticOutcome.Backoff, Attempt: 2, ElapsedMs: 12,
                RpcCode: 420, RpcReason: TelegramRpcReason.FloodWait, Phase: DiagnosticPhase.FileRequest));
            new WorkerDiagnostics(run, log).TeardownFailed(DiagnosticPhase.DisposeTelegramClient,
                new ObjectDisposedException("synthetic private detail"));
            Assert.IsTrue(log.Finish(Drain));
            Assert.AreEqual(0, log.Failures);
            Assert.AreEqual(0, log.Dropped);
        }

        var records = fixture.Records();
        var started = records[0];
        Assert.AreEqual("LaunchStarted", started.GetProperty("event").GetString());
        Assert.AreEqual("INFO", started.GetProperty("level").GetString());
        Assert.AreEqual(1, started.GetProperty("sequence").GetInt64());

        var retry = records.Single(record => record.GetProperty("event").GetString() == "TelegramRetry");
        Assert.AreEqual("WARN", retry.GetProperty("level").GetString());
        Assert.AreEqual("Telegram", retry.GetProperty("component").GetString());
        Assert.AreEqual(launch.ToString("N"), retry.GetProperty("launch").GetString());
        Assert.AreEqual(run.ToString("N"), retry.GetProperty("serviceRun").GetString());
        Assert.AreEqual(operation.ToString("N"), retry.GetProperty("operation").GetString());
        Assert.AreEqual("Backoff", retry.GetProperty("outcome").GetString());
        Assert.AreEqual(2, retry.GetProperty("attempt").GetInt32());
        Assert.AreEqual(12, retry.GetProperty("elapsedMs").GetInt64());
        Assert.AreEqual(420, retry.GetProperty("rpcCode").GetInt32());
        Assert.AreEqual("FloodWait", retry.GetProperty("rpcReason").GetString());
        Assert.AreEqual("FileRequest", retry.GetProperty("phase").GetString());
        Assert.IsFalse(string.IsNullOrEmpty(retry.GetProperty("version").GetString()));
        Assert.IsTrue(retry.TryGetProperty("@t", out _));
        var teardown = records.Single(record => record.GetProperty("event").GetString() == "WorkerTeardownFailed");
        Assert.AreEqual("DisposeTelegramClient", teardown.GetProperty("phase").GetString());
        Assert.AreEqual("ObjectDisposed", teardown.GetProperty("exceptionKind").GetString());
        Assert.IsFalse(teardown.GetRawText().Contains("synthetic private detail", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ThresholdAppliesAtOnceAndIsRemembered()
    {
        using var fixture = new Fixture();
        using (var log = fixture.Open(Guid.NewGuid()))
        {
            Assert.IsTrue(log.TrySetLevel(DiagnosticLevel.Error));
            log.Write(new(DiagnosticLevel.Info, DiagnosticComponent.Worker, DiagnosticEvent.WorkerStarted));
            log.Write(new(DiagnosticLevel.Fatal, DiagnosticComponent.Worker, DiagnosticEvent.UnsafeWriterState));
            Assert.IsTrue(log.Finish(Drain));
        }

        var events = fixture.Records().Select(record => record.GetProperty("event").GetString()).ToArray();
        CollectionAssert.DoesNotContain(events, "WorkerStarted");
        CollectionAssert.Contains(events, "UnsafeWriterState");
        Assert.AreEqual(DiagnosticLevel.Error, fixture.Preferences().Read());

        using var reopened = fixture.Open(Guid.NewGuid());
        Assert.AreEqual(DiagnosticLevel.Error, reopened.Level);
    }

    [TestMethod]
    public void FilesRollBySizeAndTheOldestAreRemoved()
    {
        using var fixture = new Fixture();
        var policy = new LogFilePolicy(FileBytes: 2_000, RetainedFiles: 3, RetainedAge: TimeSpan.FromDays(7));
        using (var log = fixture.Open(Guid.NewGuid(), policy))
        {
            for (int index = 0; index < 300; index++)
                log.Write(new(DiagnosticLevel.Trace, DiagnosticComponent.Capture, DiagnosticEvent.CaptureCommitted, Count: index));
            Assert.IsTrue(log.Finish(Drain));
            Assert.AreEqual(0, log.Failures);
            Assert.AreEqual(0, log.Dropped);
        }

        Assert.AreEqual(3, fixture.Files().Length);
        // The newest record survives; the first ones went with the removed files.
        var counts = fixture.Records().Where(record => record.TryGetProperty("count", out _))
            .Select(record => record.GetProperty("count").GetInt64()).ToArray();
        CollectionAssert.Contains(counts, 299L);
        CollectionAssert.DoesNotContain(counts, 0L);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TeleVault-diagnostics-");

        internal DiagnosticPreferences Preferences() => new(DataDirectory.Open(_root.FullName));

        internal DiagnosticLog Open(Guid launch, LogFilePolicy? policy = null)
        {
            var log = new DiagnosticLog(Preferences(), launch, policy);
            log.WaitForStartup(Drain);
            return log;
        }

        internal string[] Files() => Directory.GetFiles(Path.Combine(_root.FullName, "logs"), "televault-*.log")
            .Order(StringComparer.Ordinal).ToArray();

        internal JsonElement[] Records() => Files().SelectMany(File.ReadAllLines)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone()).ToArray();

        public void Dispose() => _root.Delete(recursive: true);
    }
}
