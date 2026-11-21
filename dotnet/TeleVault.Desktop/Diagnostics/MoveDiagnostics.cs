using System.Diagnostics;
using TeleVault.Worker;
using TeleVault.Worker.Storage;

namespace TeleVault.Diagnostics;

internal sealed class MoveDiagnostics(DiagnosticLog diagnostics, IProgress<ArchiveMovePhase>? display = null) : IProgress<ArchiveMovePhase>
{
    private readonly Guid _operation = Guid.NewGuid();
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();

    public void Report(ArchiveMovePhase phase)
    {
        DiagnosticEvent step = phase switch
        {
            ArchiveMovePhase.Preparing => DiagnosticEvent.MovePreparing,
            ArchiveMovePhase.Copying => DiagnosticEvent.MoveCopying,
            ArchiveMovePhase.Verifying => DiagnosticEvent.MoveVerifying,
            ArchiveMovePhase.Switching => DiagnosticEvent.MoveSelecting,
            _ => throw new ArgumentOutOfRangeException(nameof(phase)),
        };
        Write(DiagnosticLevel.Info, step);
        display?.Report(phase);
    }

    internal void Committed() => Write(DiagnosticLevel.Info, DiagnosticEvent.MoveCommitted, DiagnosticOutcome.Complete);

    internal void Failed(Exception error) => Write(
        error is OperationCanceledException ? DiagnosticLevel.Warn : DiagnosticLevel.Error,
        error is OperationCanceledException ? DiagnosticEvent.MoveInterrupted : DiagnosticEvent.MoveFailed,
        DiagnosticEntry.Classify(error));

    private void Write(DiagnosticLevel level, DiagnosticEvent step, DiagnosticOutcome? outcome = null) =>
        diagnostics.Write(new(level, DiagnosticComponent.Storage, step, _operation, Outcome: outcome,
            ElapsedMs: _elapsed.ElapsedMilliseconds));
}
