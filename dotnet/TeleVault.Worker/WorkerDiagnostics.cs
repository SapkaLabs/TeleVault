namespace TeleVault.Worker;

// The worker can report reviewed events and counts. Free-form strings and exceptions cannot cross this seam.
internal enum DiagnosticLevel : byte { Trace, Debug, Info, Warn, Error, Fatal }

internal enum DiagnosticComponent { Desktop, Handoff, Browser, Worker, Telegram, Capture, ArchiveWork, Media, Storage, Diagnostics }

internal enum DiagnosticEvent
{
    LaunchStarted, LaunchExited, ActivationSent, ActivationAccepted, ControlSent, ControlAccepted,
    BrowserOpened, BrowserOpenFailed, WorkerStarting, WorkerStarted, WorkerStartFailed, WorkerStopping,
    WorkerStopped, WorkerStopFailed, EndSessionStarted, EndSessionDrained, EndSessionTimedOut,
    TelegramConnecting, TelegramConnected, TelegramDisconnected, TelegramRetry,
    CaptureAdmitted, CaptureCommitted, CaptureFailed, CaptureResumed, CheckpointCommitted,
    WorkStarted, WorkCheckpointed, WorkRetry, WorkCompleted, WorkFailed,
    OriginalStarted, OriginalProgress, OriginalPublished, OriginalRetry, OriginalFailed,
    MovePreparing, MoveCopying, MoveVerifying, MoveSelecting, MoveCommitted, MoveFailed, MoveInterrupted,
    ArchiveCopyStarted, ArchiveCopyCompleted, ArchiveRestoreStarted, ArchiveRestoreCompleted, ArchiveCommandFailed,
    LevelChanged, LevelChangeFailed, UnsafeWriterState, ShutdownFailed
}

internal enum DiagnosticOutcome
{
    Complete, Canceled, Unavailable, AccessDenied, InvalidData, InvalidState, Io, Database, Transport, Backoff,
    StoragePressure, Unexpected
}

internal readonly record struct DiagnosticEntry(DiagnosticLevel Level, DiagnosticComponent Component, DiagnosticEvent Event,
    Guid Operation = default, Guid Request = default, DiagnosticOutcome? Outcome = null, long? Count = null,
    int? Attempt = null, long? ElapsedMs = null)
{
    internal static DiagnosticOutcome Classify(Exception error) => error switch
    {
        OperationCanceledException => DiagnosticOutcome.Canceled,
        UnauthorizedAccessException => DiagnosticOutcome.AccessDenied,
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => DiagnosticOutcome.Unavailable,
        InvalidDataException => DiagnosticOutcome.InvalidData,
        Microsoft.Data.Sqlite.SqliteException => DiagnosticOutcome.Database,
        IOException => DiagnosticOutcome.Io,
        InvalidOperationException => DiagnosticOutcome.InvalidState,
        System.Net.Sockets.SocketException => DiagnosticOutcome.Transport,
        _ => DiagnosticOutcome.Unexpected
    };
}

internal interface IWorkerDiagnostics
{
    void Write(Guid run, DiagnosticEntry entry);
}

internal sealed class WorkerDiagnostics(Guid run, IWorkerDiagnostics? sink)
{
    internal void Write(DiagnosticEntry entry) => sink?.Write(run, entry);
}
