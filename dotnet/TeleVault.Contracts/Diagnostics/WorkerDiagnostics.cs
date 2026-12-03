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
    LibraryRpcError, LibrarySocketError, LibraryReactorError, LibraryDecodeError, LibraryReplyShape,
    OriginalFileRedirected, WorkerTeardownFailed, LibraryDisposing
}

internal enum DiagnosticOutcome
{
    Complete, Canceled, Unavailable, AccessDenied, InvalidData, InvalidState, Io, Database, Transport, Backoff,
    StoragePressure, Unexpected, Busy
}

internal enum TelegramRpcReason
{
    MessageIdTooLow, MessageIdTooHigh, SequenceTooLow, SequenceTooHigh, InvalidServerSalt,
    StaleFileReference, FileMigration, ConnectionNotInitialized, FloodWait, RpcTimeout
}

internal enum DiagnosticPhase
{
    SourceConnection, MediaDataCenter, FileRequest, FileReferenceRefresh, MediaConfiguration,
    SuspendBulkWork, DrainAccountWork, DisposeTelegramClient, StopHost, DisposeHost,
    LiveCommon, LiveChannel, History, BulkCapture
}

internal enum DiagnosticExceptionKind
{
    Aggregate, InvalidOperation, ObjectDisposed, NullReference, Cancellation, Io, Database, Other
}

internal readonly record struct DiagnosticEntry(DiagnosticLevel Level, DiagnosticComponent Component, DiagnosticEvent Event,
    Guid Operation = default, Guid Request = default, DiagnosticOutcome? Outcome = null, long? Count = null,
    int? Attempt = null, long? ElapsedMs = null, TelegramDiscoveryProblem? DiscoveryProblem = null,
    int? RpcCode = null, int? RetryAfterSeconds = null, TelegramReplyShape? ReplyShape = null,
    TelegramRpcReason? RpcReason = null, DiagnosticPhase? Phase = null, DiagnosticExceptionKind? ExceptionKind = null,
    DateTimeOffset? FirstOccurredAt = null, DateTimeOffset? LastOccurredAt = null)
{
    internal static DiagnosticExceptionKind ExceptionKindOf(Exception error) => error switch
    {
        AggregateException { InnerExceptions.Count: 1, InnerException: { } inner } => ExceptionKindOf(inner),
        AggregateException => DiagnosticExceptionKind.Aggregate,
        ObjectDisposedException => DiagnosticExceptionKind.ObjectDisposed,
        InvalidOperationException => DiagnosticExceptionKind.InvalidOperation,
        NullReferenceException => DiagnosticExceptionKind.NullReference,
        OperationCanceledException => DiagnosticExceptionKind.Cancellation,
        System.Data.Common.DbException => DiagnosticExceptionKind.Database,
        IOException => DiagnosticExceptionKind.Io,
        _ => DiagnosticExceptionKind.Other
    };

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

    internal void TeardownFailed(DiagnosticPhase phase, Exception error) =>
        Write(new(DiagnosticLevel.Error, DiagnosticComponent.Worker, DiagnosticEvent.WorkerTeardownFailed,
            Outcome: DiagnosticEntry.Classify(error), Phase: phase, ExceptionKind: DiagnosticEntry.ExceptionKindOf(error)));
}
