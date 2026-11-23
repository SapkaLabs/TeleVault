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
        private readonly StreamWriter _output;
        private readonly Initialize _initialize;
        private readonly Trace _trace;
        private string? _phase;

        private BenchmarkSqlTrace(string path)
        {
            _output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            _trace = WriteStatement;
            _initialize = (database, _, _) => sqlite3_trace_v2(database, Profile, _trace, 0);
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
                _output.Flush();
            }
        }

        private int WriteStatement(uint _, nint context, nint statement, nint nanoseconds)
        {
            lock (_output)
            {
                if (_phase is { } phase && Marshal.PtrToStringUTF8(sqlite3_sql(statement)) is { } sql)
                    _output.WriteLine(JsonSerializer.Serialize(new { phase, ns = Marshal.ReadInt64(nanoseconds), sql }));
            }
            return 0;
        }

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
