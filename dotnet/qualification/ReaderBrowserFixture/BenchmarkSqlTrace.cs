using System.Runtime.InteropServices;
using System.Text.Json;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    // Install before any benchmark connection opens, including the baseline's short-lived readers.
    // SQLite returns the original statement text here. Do not log expanded parameter values.
    private sealed class BenchmarkSqlTrace : IDisposable
    {
        private const uint Profile = 0x02;
        private const uint Statement = 0x01;
        private const uint Row = 0x04;
        private readonly StreamWriter _output;
        private readonly Initialize _initialize;
        private readonly Trace _trace;
        private readonly Dictionary<nint, int> _replayRows = [];
        private string? _phase = "startup";

        private BenchmarkSqlTrace(string path)
        {
            string log = $"{path}.{Environment.ProcessId}.jsonl";
            _output = new StreamWriter(new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            _trace = WriteStatement;
            _initialize = (database, _, _) => sqlite3_trace_v2(database, Statement | Profile | Row, _trace, 0);
            if (sqlite3_auto_extension(_initialize) != 0)
            {
                _output.Dispose();
                throw new InvalidOperationException("SQLite did not enable benchmark SQL tracing.");
            }
        }

        internal static BenchmarkSqlTrace? Start() =>
            Environment.GetEnvironmentVariable("TELEVAULT_BENCH_SQL_LOG") is { Length: > 0 } log ? new(log) : null;

        internal void SetPhase(string phase)
        {
            lock (_output)
            {
                _phase = phase == "off" ? null : phase;
                _replayRows.Clear();
                _output.Flush();
            }
        }

        private int WriteStatement(uint mask, nint context, nint statement, nint payload)
        {
            lock (_output)
            {
                if (_phase is not { } phase)
                    return 0;
                if (mask == Row)
                {
                    if (_replayRows.TryGetValue(statement, out int rows))
                        _replayRows[statement] = rows + 1;
                    return 0;
                }
                if (Marshal.PtrToStringUTF8(sqlite3_sql(statement)) is not { } sql)
                    return 0;
                if (mask == Statement && IsReplayQuery(sql))
                    _replayRows[statement] = 0;
                if (mask == Profile)
                {
                    int? replayRows = _replayRows.Remove(statement, out int count) ? count : null;
                    _output.WriteLine(JsonSerializer.Serialize(new { phase, ns = Marshal.ReadInt64(payload), replayRows, sql }));
                }
            }
            return 0;
        }

        private static bool IsReplayQuery(string sql) => sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
            (sql.Contains("FROM browser_notifications", StringComparison.OrdinalIgnoreCase) ||
            sql.Contains("FROM \"BrowserNotification\"", StringComparison.OrdinalIgnoreCase)) &&
            sql.Contains(" > ", StringComparison.Ordinal) && sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase);

        public void Dispose()
        {
            sqlite3_cancel_auto_extension(_initialize);
            lock (_output)
            {
                _phase = null;
                _output.Dispose();
            }
            GC.KeepAlive(_trace);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Initialize(nint database, nint error, nint api);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Trace(uint mask, nint context, nint statement, nint nanoseconds);

        [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_auto_extension(Initialize initialize);

        [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_cancel_auto_extension(Initialize initialize);

        [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_trace_v2(nint database, uint mask, Trace trace, nint context);

        [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)]
        private static extern nint sqlite3_sql(nint statement);
    }
}
