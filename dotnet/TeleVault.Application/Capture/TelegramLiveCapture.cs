using TeleVault.Application;
using TeleVault.Contracts;
using System.Collections.Immutable;
using System.Diagnostics;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed class TelegramLiveCapture(ICaptureArchive archive, WorkerDiagnostics? diagnostics = null, CaptureLiveness? liveness = null)
{
    internal async Task<bool> ReceiveAsync(Principal principal, LiveCaptureAuthority authority, ITelegramLiveSource source, Guid operation = default,
        TelegramRequestBudget budget = default)
    {
        var resume = AccessAdmission.InRuntime(principal, authority, () => archive.ReadLiveResume(authority.Scope));
        var checkpoint = TelegramReceiveCheckpoint.Read(resume.Position);
        if (checkpoint.Common.Pts == 0)
        {
            var initial = await budget.ReadAsync(source.ReadCommonPositionAsync);
            ValidatePosition(initial);
            var initialized = new EligibleCheckpoint((checkpoint with { Common = initial }).Write(), resume.ProtectedPeers);
            return CommitContact(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), initialized, [], CaptureCoverage.Unverified), operation);
        }

        var difference = await budget.ReadAsync(() => source.ReadCommonDifferenceAsync(checkpoint.Common));
        if (resume.Receiving && difference.Eligible == checkpoint.Common && difference.Inputs.IsEmpty && difference.Coverage is null)
        {
            liveness?.Record(authority);
            return true;
        }
        if (difference.Eligible is null && difference.RecoveryFloor is null && checkpoint.CommonHole)
        {
            liveness?.Record(authority);
            return true;
        }

        var position = difference.Eligible ?? checkpoint.Common;
        if (difference.RecoveryFloor is { } floor)
        {
            position = await budget.ReadAsync(source.ReadCommonPositionAsync);
            ValidatePosition(position);
            if (position.Pts < floor || position.Qts < checkpoint.Common.Qts || position.Date < checkpoint.Common.Date)
                throw new InvalidDataException("Telegram's recovery position is behind the reported gap.");
        }

        var next = checkpoint with
        {
            Common = position,
            CommonHole = difference.Eligible is null || checkpoint.CommonHole,
        };
        var proposed = new EligibleCheckpoint(next.Write(), resume.ProtectedPeers);
        return CommitContact(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), proposed, difference.Inputs, difference.Coverage), operation);
    }

    internal async Task<bool> ReceiveChannelAsync(Principal principal, LiveCaptureAuthority authority, ITelegramLiveSource source, TelegramPeer channel,
        Guid operation = default, TelegramRequestBudget budget = default)
    {
        var resume = AccessAdmission.InRuntime(principal, authority, () => archive.ReadLiveResume(authority.Scope));
        var checkpoint = TelegramReceiveCheckpoint.Read(resume.Position);
        int? saved = checkpoint.Channels.TryGetValue(channel.Id, out int pts) && pts > 0 ? pts : null;
        TelegramChannelRead? recovered;
        try { recovered = await budget.ReadAsync(() => source.ReadChannelAsync(channel, saved, resume.ProtectedPeers)); }
        catch (TelegramCaptureUnavailableException error) when (error.Kind == TelegramCaptureFailureKind.PeerAccess && !error.FloodWait)
        {
            if (!checkpoint.ChannelHoles.Contains(channel.Id))
            {
                var missing = checkpoint with { ChannelHoles = checkpoint.ChannelHoles.Add(channel.Id) };
                var interrupted = new EligibleCheckpoint(missing.Write(), resume.ProtectedPeers);
                Commit(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), interrupted, [], CaptureCoverage.Interrupted), operation);
            }
            throw;
        }
        if (recovered is null)
            return false;
        var page = recovered.Page;
        if (resume.Receiving && saved == page.Eligible && page.Inputs.IsEmpty && page.Coverage is null &&
            recovered.ProtectedPeers.AsSpan().SequenceEqual(resume.ProtectedPeers.AsSpan()))
        {
            if (saved.HasValue)
                liveness?.Record(authority);
            return saved.HasValue;
        }
        if (page.Eligible is null && page.RecoveryFloor is null && checkpoint.ChannelHoles.Contains(channel.Id))
            return false;

        var next = checkpoint;
        if ((page.Eligible ?? page.RecoveryFloor) is { } position)
            next = next with { Channels = checkpoint.Channels.SetItem(channel.Id, position) };
        if (page.Eligible is null)
            next = next with { ChannelHoles = checkpoint.ChannelHoles.Add(channel.Id) };
        var proposed = new EligibleCheckpoint(next.Write(), recovered.ProtectedPeers);
        var committed = Commit(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), proposed, page.Inputs, page.Coverage), operation);
        bool contacted = committed && (page.Eligible.HasValue || page.RecoveryFloor.HasValue || !page.Inputs.IsEmpty);
        if (contacted)
            liveness?.Record(authority);
        return contacted;
    }

    private bool CommitContact(Principal principal, LiveCaptureBatch batch, Guid operation)
    {
        if (!Commit(principal, batch, operation))
            return false;
        liveness?.Record(batch.Authority);
        return true;
    }

    private bool Commit(Principal principal, LiveCaptureBatch batch, Guid operation)
    {
        long started = Stopwatch.GetTimestamp();
        diagnostics?.Write(new(DiagnosticLevel.Trace, DiagnosticComponent.Capture, DiagnosticEvent.CaptureAdmitted,
            operation, Count: batch.Inputs.Length));
        var committed = AccessAdmission.InRuntime(principal, batch.Authority, () => archive.CommitLive(batch));
        long milliseconds = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (committed == CaptureCommit.Committed)
        {
            diagnostics?.Write(new(DiagnosticLevel.Trace, DiagnosticComponent.Capture, DiagnosticEvent.CaptureCommitted, operation,
                Outcome: DiagnosticOutcome.Complete, Count: batch.Inputs.Length, ElapsedMs: milliseconds));
            if (batch.Checkpoint is not null)
                diagnostics?.Write(new(DiagnosticLevel.Debug, DiagnosticComponent.Capture, DiagnosticEvent.CheckpointCommitted, operation,
                    Outcome: DiagnosticOutcome.Complete));
        }
        else if (committed != CaptureCommit.AlreadyCommitted)
        {
            diagnostics?.Write(new(DiagnosticLevel.Warn, DiagnosticComponent.Capture, DiagnosticEvent.CaptureFailed, operation,
                Outcome: DiagnosticOutcome.InvalidState, ElapsedMs: milliseconds));
        }
        return committed is CaptureCommit.Committed or CaptureCommit.AlreadyCommitted;
    }

    private static void ValidatePosition(TelegramCommonPosition value)
    {
        if (value.Pts <= 0 || value.Qts < 0 || value.Seq < 0 || value.Date <= DateTime.UnixEpoch)
            throw new InvalidDataException("Telegram returned an invalid starting receive position.");
    }
}
