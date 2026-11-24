using TeleVault.Worker.Telegram;

namespace TeleVault.Worker;

// The worker can report reviewed events and counts. Free-form strings and exceptions cannot cross this seam.
internal enum DiagnosticComponent { Desktop, Handoff, Browser, Worker, Telegram, Capture, ArchiveWork, Media, Storage, Diagnostics, WTelegram }

internal enum DiagnosticEvent
{
    LaunchStarted, LaunchExited, ActivationSent, ActivationAccepted, ControlSent, ControlAccepted,
    BrowserOpened, BrowserOpenFailed, WorkerStarting, WorkerStarted, WorkerStartFailed, WorkerStopping,
    WorkerStopped, WorkerStopFailed, EndSessionStarted, EndSessionDrained, EndSessionTimedOut,
    TelegramConnecting, TelegramConnected, TelegramDisconnected, TelegramRetry,
    TelegramDiscoveryStarted, TelegramDiscoveryCompleted, TelegramDiscoveryFailed,
    CaptureAdmitted, CaptureCommitted, CaptureFailed, CaptureResumed, CheckpointCommitted,
    WorkStarted, WorkCheckpointed, WorkRetry, WorkCompleted, WorkFailed,
    OriginalStarted, OriginalProgress, OriginalPublished, OriginalRetry, OriginalFailed,
    StartupFailed,
    LevelChanged, LevelChangeFailed, UnsafeWriterState, ShutdownFailed,
    LibraryStarted, LibraryConnecting, LibraryConnected, LibraryDisconnected, LibraryDisposed,
    LibraryDialogsRequested, LibraryDialogsReceived, LibraryDialogsSliceReceived, LibraryDialogsNotModified,
    LibraryRpcError, LibrarySocketError, LibraryReactorError, LibraryDecodeError, LibraryReplyShape
}

internal enum DiagnosticOutcome
{
    Complete, Canceled, Unavailable, AccessDenied, InvalidData, InvalidState, Io, Database, Transport, Backoff,
    StoragePressure, Unexpected, Busy
}

internal readonly record struct DiagnosticEntry(DiagnosticLevel Level, DiagnosticComponent Component, DiagnosticEvent Event,
    Guid Operation = default, Guid Request = default, DiagnosticOutcome? Outcome = null, long? Count = null,
    int? Attempt = null, long? ElapsedMs = null, TelegramDiscoveryProblem? DiscoveryProblem = null,
    int? RpcCode = null, int? RetryAfterSeconds = null, TelegramReplyShape? ReplyShape = null)
{
    internal static DiagnosticOutcome Classify(Exception error) => error switch
    {
        OperationCanceledException => DiagnosticOutcome.Canceled,
        UnauthorizedAccessException => DiagnosticOutcome.AccessDenied,
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => DiagnosticOutcome.Unavailable,
        InvalidDataException => DiagnosticOutcome.InvalidData,
        System.Data.Common.DbException => DiagnosticOutcome.Database,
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
