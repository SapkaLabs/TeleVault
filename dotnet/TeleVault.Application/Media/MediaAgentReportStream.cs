using System.Buffers.Binary;
using System.Text.Json;

namespace TeleVault.Worker.Storage;

// A bounded, one-way adapter for the isolated qualification agent.
internal static class MediaAgentReportStream
{
    private const int MaximumFrameBytes = 1024;

    internal static async Task<int> ReceiveAsync(Stream stream, DownloadService downloads, CancellationToken cancellation)
    {
        int accepted = 0;
        var header = new byte[4];
        var frame = new byte[MaximumFrameBytes];
        while (await stream.ReadAtLeastAsync(header, header.Length, false, cancellation).ConfigureAwait(false) == header.Length)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is <= 0 or > MaximumFrameBytes)
                throw new InvalidDataException("Invalid media-agent report frame.");
            if (await stream.ReadAtLeastAsync(frame.AsMemory(0, length), length, false, cancellation)
                .ConfigureAwait(false) != length)
                break;
            var wire = JsonSerializer.Deserialize<ReportFrame>(frame.AsSpan(0, length));
            if (wire is not null && wire.Workspace > 0 && wire.Account > 0 &&
                wire.Stage is MediaAgentStage.Active or MediaAgentStage.Received or MediaAgentStage.Finished &&
                downloads.Report(wire.ToReport()))
                accepted++;
        }
        return accepted;
    }

    internal static async Task WriteAsync(Stream stream, MediaAgentReport report, CancellationToken cancellation)
    {
        var frame = JsonSerializer.SerializeToUtf8Bytes(ReportFrame.FromReport(report));
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, frame.Length);
        await stream.WriteAsync(header, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(frame, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }

    private sealed record ReportFrame(long Workspace, long Account, long Generation, long PolicyRevision, long ControlRevision,
        long Job, long Attempt, long Sequence, MediaAgentStage Stage, int Bytes)
    {
        internal MediaAgentReport ToReport() => new(new(new(new(Workspace, Account), Generation, PolicyRevision, ControlRevision),
            Job, Attempt), Sequence, Stage, Bytes);

        internal static ReportFrame FromReport(MediaAgentReport report)
        {
            var attempt = report.Attempt;
            var authority = attempt.Authority;
            return new(authority.Scope.WorkspaceId, authority.Scope.AccountId, authority.Generation, authority.PolicyRevision,
                authority.ControlRevision, attempt.Job, attempt.Attempt, report.Sequence, report.Stage, report.Bytes);
        }
    }
}
