using System.Reflection;
using System.Threading.Channels;
using TeleVault.Worker;

namespace TeleVault.Diagnostics;

internal sealed class DiagnosticLog : IWorkerDiagnostics, IDisposable
{
    private const int QueueCapacity = 1_024;
    private readonly Channel<Record> _queue = Channel.CreateBounded<Record>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false,
    });
    private readonly object _settings = new();
    private readonly object _enqueue = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _writer;
    private readonly LogFilePolicy _policy;
    private long _failures;
    private long _dropped;
    private long _sequence;
    private int _level;
    private int _finishRequested;

    internal DiagnosticLog(DiagnosticPreferences preferences, Guid launch, LogFilePolicy? policy = null)
    {
        Preferences = preferences;
        Launch = launch;
        _policy = policy ?? LogFilePolicy.Production;
        try { _level = (int)preferences.Read(); }
        catch (Exception error) when (IsFileFailure(error))
        {
            _level = (int)preferences.DefaultLevel;
            RecordFailure();
        }
        _writer = Task.Run(WriteFilesAsync);
        Write(new(DiagnosticLevel.Info, DiagnosticComponent.Desktop, DiagnosticEvent.LaunchStarted));
    }

    internal DiagnosticPreferences Preferences { get; }
    internal Guid Launch { get; }
    internal DiagnosticLevel Level => (DiagnosticLevel)Volatile.Read(ref _level);
    internal long Failures => Interlocked.Read(ref _failures);
    internal long Dropped => Interlocked.Read(ref _dropped);

    internal void WaitForStartup(TimeSpan budget)
    {
        if (!_started.Task.Wait(budget))
            RecordFailure();
    }

    internal bool TrySetLevel(DiagnosticLevel level)
    {
        lock (_settings)
        {
            try { Preferences.Save(level); }
            catch (Exception error) when (IsFileFailure(error))
            {
                RecordFailure();
                Write(new(DiagnosticLevel.Error, DiagnosticComponent.Diagnostics, DiagnosticEvent.LevelChangeFailed,
                    Outcome: DiagnosticEntry.Classify(error)));
                return false;
            }
            Volatile.Write(ref _level, (int)level);
            Write(new(DiagnosticLevel.Info, DiagnosticComponent.Diagnostics, DiagnosticEvent.LevelChanged));
            return true;
        }
    }

    internal void Write(DiagnosticEntry entry) => Write(Guid.Empty, entry);

    public void Write(Guid run, DiagnosticEntry entry)
    {
        if (entry.Level < Level)
            return;
        lock (_enqueue)
            Enqueue(new(DateTimeOffset.UtcNow, Launch, ++_sequence, run, entry));
    }

    // The resident writes the verified handoff client's first record through the single file owner.
    internal void WriteHandoff(Guid clientLaunch, DiagnosticEntry entry)
    {
        if (entry.Level >= Level)
            Enqueue(new(DateTimeOffset.UtcNow, clientLaunch, 1, Guid.Empty, entry));
    }

    private void Enqueue(Record record)
    {
        if (!_queue.Writer.TryWrite(record))
            Interlocked.Increment(ref _dropped);
    }

    private async Task WriteFilesAsync()
    {
        try
        {
            var assembly = typeof(DiagnosticLog).Assembly;
            string version = assembly.GetName().Version!.ToString();
            string build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? version;
            using var folder = Preferences.PinFolder();
            using var writer = new DiagnosticFileWriter(Preferences.Folder, _policy, RecordFailure);
            _started.TrySetResult();
            await foreach (Record record in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try { writer.Write(record, version, build); }
                catch (Exception error) when (IsFileFailure(error) || error is java.lang.RuntimeException or NLog.NLogRuntimeException)
                {
                    RecordFailure();
                    Interlocked.Increment(ref _dropped);
                }
            }
        }
        catch (Exception)
        {
            // Degraded logging is visible in Settings. Never route raw provider or filesystem errors to another logger.
            RecordFailure();
        }
        finally
        {
            _started.TrySetResult();
            _queue.Writer.TryComplete();
            while (_queue.Reader.TryRead(out _))
                Interlocked.Increment(ref _dropped);
        }
    }

    private void RecordFailure() => Interlocked.Increment(ref _failures);

    internal static bool IsFileFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException;

    internal bool Finish(TimeSpan budget)
    {
        if (Interlocked.Exchange(ref _finishRequested, 1) != 0)
            return _writer.IsCompleted;
        _queue.Writer.TryComplete();
        if (_writer.Wait(budget))
            return true;
        RecordFailure();
        return false;
    }

    public void Dispose() => Finish(TimeSpan.FromSeconds(1));

    internal readonly record struct Record(DateTimeOffset Timestamp, Guid Launch, long Sequence, Guid Run, DiagnosticEntry Entry);
}
