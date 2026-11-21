using System.Globalization;
using NLog.Config;
using NLog.Targets;
using org.apache.logging.log4j;
using org.apache.logging.log4j.core.appender;
using org.apache.logging.log4j.core.config;
using org.apache.logging.log4j.core.impl;
using org.apache.logging.log4j.layout.template.json;
using org.apache.logging.log4j.message;
using org.apache.logging.log4j.status;
using TeleVault.Worker;
using Log4jMessage = org.apache.logging.log4j.message.Message;

namespace TeleVault.Diagnostics;

// Both frameworks own their normal routing and file lifecycle. The app supplies a bounded, typed event stream.
internal sealed class DiagnosticFileWriter : IDisposable
{
    private const string LoggerName = "TeleVault.Diagnostics";
    private readonly NLog.LogFactory _logging = new() { ThrowExceptions = true };
    private readonly WriterHealth _health;
    private readonly org.apache.logging.log4j.core.LoggerContext _context;
    private readonly NLog.Logger _logger;

    internal DiagnosticFileWriter(string folder, LogFilePolicy policy, Action failed)
    {
        string configuration = Path.Combine(folder, "log4j2.xml");
        File.WriteAllText(configuration, policy.Configuration(structured: true));
        java.util.TimeZone.setDefault(java.util.TimeZone.getTimeZone("UTC"));
        java.lang.System.setProperty("teleVaultLogDir", folder);
        java.lang.System.setProperty("log4j2.provider", typeof(Log4jProvider).FullName);
        java.lang.Thread.currentThread().setContextClassLoader(((java.lang.Class)typeof(JsonTemplateLayout)).getClassLoader());
        _health = new WriterHealth(failed);
        StatusLogger.getLogger().registerListener(_health);
        try
        {
            _context = Configurator.initialize("TeleVault", configuration);
            try
            {
                var appender = _context.getConfiguration().getAppender("Probe");
                if (appender is not RollingFileAppender || appender.getLayout() is not JsonTemplateLayout)
                    throw new IOException("The diagnostic appender is unavailable.");
                var writer = _context.getLogger(LoggerName);
                var target = new MethodCallTarget("TeleVaultDiagnostics", (entry, _) =>
                {
                    if (entry.Properties["record"] is not Log4jMessage record)
                        throw new InvalidDataException("The diagnostic record is unavailable.");
                    writer.log(Level.valueOf(entry.Level.Name.ToUpperInvariant()), record);
                });
                var routing = new LoggingConfiguration(_logging);
                routing.AddRuleForAllLevels(target);
                _logging.Configuration = routing;
                _logger = _logging.GetLogger(LoggerName);
            }
            catch
            {
                _context.stop(1, java.util.concurrent.TimeUnit.SECONDS);
                throw;
            }
        }
        catch
        {
            StatusLogger.getLogger().removeListener(_health);
            _logging.Dispose();
            throw;
        }
    }

    internal void Write(DiagnosticLog.Record record, string version, string build)
    {
        var entry = record.Entry;
        var message = new StringMapMessage();
        message.put("timestamp", record.Timestamp.ToString("O", CultureInfo.InvariantCulture));
        message.put("level", DiagnosticPreferences.Name(entry.Level));
        message.put("event", entry.Event.ToString());
        message.put("component", entry.Component.ToString());
        message.put("version", version);
        message.put("build", build);
        message.put("launch", record.Launch.ToString("N"));
        message.put("sequence", record.Sequence.ToString(CultureInfo.InvariantCulture));
        if (record.Run != Guid.Empty)
            message.put("serviceRun", record.Run.ToString("N"));
        if (entry.Operation != Guid.Empty)
            message.put("operation", entry.Operation.ToString("N"));
        if (entry.Request != Guid.Empty)
            message.put("request", entry.Request.ToString("N"));
        if (entry.Outcome is { } outcome)
            message.put("outcome", outcome.ToString());
        if (entry.Count is { } count)
            message.put("count", count.ToString(CultureInfo.InvariantCulture));
        if (entry.Attempt is { } attempt)
            message.put("attempt", attempt.ToString(CultureInfo.InvariantCulture));
        if (entry.ElapsedMs is { } elapsed)
            message.put("elapsedMs", elapsed.ToString(CultureInfo.InvariantCulture));

        var routed = new NLog.LogEventInfo(NLog.LogLevel.FromString(entry.Level.ToString()), LoggerName, entry.Event.ToString());
        routed.Properties["record"] = message;
        _logger.Log(routed);
    }

    public void Dispose()
    {
        try
        {
            _logging.Flush(TimeSpan.FromMilliseconds(250));
            _logging.Dispose();
        }
        finally
        {
            try
            {
                if (!_context.stop(1, java.util.concurrent.TimeUnit.SECONDS))
                    _health.RecordFailure();
            }
            finally { StatusLogger.getLogger().removeListener(_health); }
        }
    }

    private sealed class WriterHealth(Action failed) : java.lang.Object, StatusListener
    {
        public Level getStatusLevel() => Level.ERROR;
        public void log(StatusData data) => RecordFailure();
        internal void RecordFailure() => failed();
        public void close() { }
        public void Dispose() { }
    }
}
