using TeleVault.Application;
using TeleVault.Contracts;
using System.Collections.Immutable;
using System.Diagnostics;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed class TelegramLiveCapture(ICaptureArchive archive, WorkerDiagnostics? diagnostics = null, CaptureLiveness? liveness = null)
{
    internal async Task ReceiveAsync(Principal principal, LiveCaptureAuthority authority, ITelegramLiveSource source, Guid operation = default)
    {
        var resume = AccessAdmission.InRuntime(principal, authority, () => archive.ReadLiveResume(authority.Scope));
        var checkpoint = TelegramReceiveCheckpoint.Read(resume.Position);
        if (checkpoint.Common.Pts == 0)
        {
            var initial = await source.ReadCommonPositionAsync();
            ValidatePosition(initial);
            var initialized = new EligibleCheckpoint((checkpoint with { Common = initial }).Write(), resume.ProtectedPeers);
            Commit(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), initialized, [], CaptureCoverage.Unverified), operation);
            liveness?.Record(authority);
            return;
        }

        var difference = await source.ReadCommonDifferenceAsync(checkpoint.Common);
        if (resume.Receiving && difference.Eligible == checkpoint.Common && difference.Inputs.IsEmpty && difference.Coverage is null)
        {
            liveness?.Record(authority);
            return;
        }
        if (difference.Eligible is null && difference.RecoveryFloor is null && checkpoint.CommonHole)
        {
            liveness?.Record(authority);
            return;
        }

        var position = difference.Eligible ?? checkpoint.Common;
        if (difference.RecoveryFloor is { } floor)
        {
            position = await source.ReadCommonPositionAsync();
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
        Commit(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), proposed, difference.Inputs, difference.Coverage), operation);
        liveness?.Record(authority);
    }

    internal async Task ReceiveChannelAsync(Principal principal, LiveCaptureAuthority authority, ITelegramLiveSource source, TelegramPeer channel,
        Guid operation = default)
    {
        var resume = AccessAdmission.InRuntime(principal, authority, () => archive.ReadLiveResume(authority.Scope));
        var checkpoint = TelegramReceiveCheckpoint.Read(resume.Position);
        int? saved = checkpoint.Channels.TryGetValue(channel.Id, out int pts) && pts > 0 ? pts : null;
        var recovered = await source.ReadChannelAsync(channel, saved, resume.ProtectedPeers);
        if (recovered is null)
            return;
        var page = recovered.Page;
        if (resume.Receiving && saved == page.Eligible && page.Inputs.IsEmpty && page.Coverage is null &&
            recovered.ProtectedPeers.AsSpan().SequenceEqual(resume.ProtectedPeers.AsSpan()))
        {
            if (saved.HasValue)
                liveness?.Record(authority);
            return;
        }
        if (page.Eligible is null && page.RecoveryFloor is null && checkpoint.ChannelHoles.Contains(channel.Id))
            return;

        var next = checkpoint;
        if ((page.Eligible ?? page.RecoveryFloor) is { } position)
            next = next with { Channels = checkpoint.Channels.SetItem(channel.Id, position) };
        if (page.Eligible is null)
            next = next with { ChannelHoles = checkpoint.ChannelHoles.Add(channel.Id) };
        var proposed = new EligibleCheckpoint(next.Write(), recovered.ProtectedPeers);
        Commit(principal, new LiveCaptureBatch(authority, resume.Receipt, Guid.NewGuid(), proposed, page.Inputs, page.Coverage), operation);
        if (page.Eligible.HasValue || page.RecoveryFloor.HasValue || !page.Inputs.IsEmpty)
            liveness?.Record(authority);
    }

    private void Commit(Principal principal, LiveCaptureBatch batch, Guid operation)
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
    }

    private static void ValidatePosition(TelegramCommonPosition value)
    {
        if (value.Pts <= 0 || value.Qts < 0 || value.Seq < 0 || value.Date <= DateTime.UnixEpoch)
            throw new InvalidDataException("Telegram returned an invalid starting receive position.");
    }
}
