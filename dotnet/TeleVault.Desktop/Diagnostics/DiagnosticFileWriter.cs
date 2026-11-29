using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Parsing;
using TeleVault.Worker;

namespace TeleVault.Diagnostics;

// Serilog's rolling file sink owns the file lifecycle. The app supplies a bounded, typed event stream.
internal sealed class DiagnosticFileWriter : IDisposable
{
    private static readonly MessageTemplate Template = new MessageTemplateParser().Parse("{component} {event}");
    private readonly Logger _logger;

    internal DiagnosticFileWriter(string folder, LogFilePolicy policy, Action failed)
    {
        // The sink reports write failures here instead of throwing into the application.
        SelfLog.Enable(_ => failed());
        _logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(new CompactJsonFormatter(), Path.Combine(folder, "televault-.log"),
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: policy.FileBytes,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: policy.RetainedFiles,
                retainedFileTimeLimit: policy.RetainedAge)
            .CreateLogger();
    }

    internal void Write(DiagnosticLog.Record record, string version, string build)
    {
        var entry = record.Entry;
        var properties = new List<LogEventProperty>(19)
        {
            Text("level", DiagnosticPreferences.Name(entry.Level)),
            Text("event", entry.Event.ToString()),
            Text("component", entry.Component.ToString()),
            Text("version", version),
            Text("build", build),
            Text("launch", record.Launch.ToString("N")),
            Number("sequence", record.Sequence),
        };
        if (record.Run != Guid.Empty)
            properties.Add(Text("serviceRun", record.Run.ToString("N")));
        if (entry.Operation != Guid.Empty)
            properties.Add(Text("operation", entry.Operation.ToString("N")));
        if (entry.Request != Guid.Empty)
            properties.Add(Text("request", entry.Request.ToString("N")));
        if (entry.Outcome is { } outcome)
            properties.Add(Text("outcome", outcome.ToString()));
        if (entry.Count is { } count)
            properties.Add(Number("count", count));
        if (entry.Attempt is { } attempt)
            properties.Add(Number("attempt", attempt));
        if (entry.ElapsedMs is { } elapsed)
            properties.Add(Number("elapsedMs", elapsed));

        if (entry.DiscoveryProblem is { } problem)
            properties.Add(Text("discoveryProblem", problem.ToString()));
        if (entry.RpcCode is { } rpcCode)
            properties.Add(Number("rpcCode", rpcCode));
        if (entry.RpcReason is { } rpcReason)
            properties.Add(Text("rpcReason", rpcReason.ToString()));
        if (entry.Phase is { } phase)
            properties.Add(Text("phase", phase.ToString()));
        if (entry.ExceptionKind is { } exceptionKind)
            properties.Add(Text("exceptionKind", exceptionKind.ToString()));
        if (entry.RetryAfterSeconds is { } retryAfterSeconds)
            properties.Add(Number("retryAfterSeconds", retryAfterSeconds));
        if (entry.FirstOccurredAt is { } firstOccurredAt)
            properties.Add(new LogEventProperty("firstOccurredAt", new ScalarValue(firstOccurredAt)));
        if (entry.LastOccurredAt is { } lastOccurredAt)
            properties.Add(new LogEventProperty("lastOccurredAt", new ScalarValue(lastOccurredAt)));
        if (entry.ReplyShape is { } shape)
        {
            var fields = new List<LogEventProperty> { Text("kind", shape.Kind.ToString()) };
            fields.AddRange(shape.Counts.OrderBy(count => count.Key).Select(count => Number(count.Key.ToString(), count.Value)));
            properties.Add(new LogEventProperty("replyShape", new StructureValue(fields)));
        }

        _logger.Write(new LogEvent(record.Timestamp, Severity(entry.Level), exception: null, Template, properties));
    }

    public void Dispose()
    {
        try { _logger.Dispose(); }
        finally { SelfLog.Disable(); }
    }

    private static LogEventLevel Severity(DiagnosticLevel level) => level switch
    {
        DiagnosticLevel.Trace => LogEventLevel.Verbose,
        DiagnosticLevel.Debug => LogEventLevel.Debug,
        DiagnosticLevel.Info => LogEventLevel.Information,
        DiagnosticLevel.Warn => LogEventLevel.Warning,
        DiagnosticLevel.Error => LogEventLevel.Error,
        DiagnosticLevel.Fatal => LogEventLevel.Fatal,
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    private static LogEventProperty Text(string name, string value) => new(name, new ScalarValue(value));

    private static LogEventProperty Number(string name, long value) => new(name, new ScalarValue(value));
}
