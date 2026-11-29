using System.IO.Compression;
using TeleVault.Application;
using TeleVault.Contracts;

namespace TeleVault.Worker.Storage;

// One local execution slot, independent of the Telegram transfer slots. Providers are supplied by the qualification host.
internal sealed class MediaProcessingService(IArchiveMetadata archive, IBinaryStore originals, TimeProvider clock)
{
    private readonly SemaphoreSlim _capacity = new(1, 1);
    private readonly MediaAgentReports _reports = new(clock);
    private readonly Lock _statusGate = new();
    private readonly Dictionary<AccountArchive, MediaProcessingStatus> _status = [];
    private long _attempt;

    internal bool TryBeginOriginalMaintenance() => _capacity.Wait(0);
    internal void EndOriginalMaintenance() => _capacity.Release();

    internal MediaProcessingStatus? Read(Principal principal, AccountArchive scope) =>
        AccessAdmission.InAccount(principal, scope, () =>
        {
            lock (_statusGate)
                return _status.GetValueOrDefault(scope);
        }, WorkspaceRole.Operator);

    internal Task<MediaProcessingState> TranscribeAsync(Principal principal, LiveCaptureAuthority authority, MediaRevisionId revision,
        Guid delivery, long? expected, Func<ReadOnlyMemory<byte>, CancellationToken, Task<TranscriptResult>> transcribe,
        CancellationToken cancellation) => RunAsync(principal, authority, revision, delivery, MediaProcessingKind.Transcription,
        async (manifest, input, token) =>
        {
            var result = await transcribe(input, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return AccessAdmission.InAccount(principal, authority.Scope,
                () => archive.TryRetainTranscript(authority, revision, delivery, expected, result, manifest) is not null,
                WorkspaceRole.Operator) ? MediaProcessingState.Complete : MediaProcessingState.Superseded;
        }, cancellation);

    internal Task<MediaProcessingState> CompressAsync(Principal principal, LiveCaptureAuthority authority, MediaRevisionId revision,
        Guid delivery, CancellationToken cancellation) => RunAsync(principal, authority, revision, delivery, MediaProcessingKind.Compression,
        async (manifest, input, token) =>
        {
            var compressed = await CompressAndVerifyAsync(input, token).ConfigureAwait(false);
            if (compressed.Length >= input.Length)
                return MediaProcessingState.NoSavings;
            token.ThrowIfCancellationRequested();
            return AccessAdmission.InAccount(principal, authority.Scope,
                () => archive.TryRetainCompressedCopy(authority, revision, delivery, manifest, compressed),
                WorkspaceRole.Operator) ? MediaProcessingState.Complete : MediaProcessingState.Superseded;
        }, cancellation);

    private async Task<MediaProcessingState> RunAsync(Principal principal, LiveCaptureAuthority authority, MediaRevisionId revision,
        Guid delivery, MediaProcessingKind kind,
        Func<MediaManifest, ReadOnlyMemory<byte>, CancellationToken, Task<MediaProcessingState>> process,
        CancellationToken cancellation)
    {
        if (delivery == Guid.Empty)
            throw new ArgumentException("A stable processing delivery identity is required.", nameof(delivery));
        AccessAdmission.InAccount(principal, authority.Scope, () => true, WorkspaceRole.Operator);
        await _capacity.WaitAsync(cancellation).ConfigureAwait(false);
        var attempt = new MediaAgentAttempt(authority, revision.Value, Interlocked.Increment(ref _attempt));
        var outcome = MediaProcessingState.Failed;
        try
        {
            if (!_reports.Begin(attempt) || !_reports.TryReport(new(attempt, 1, MediaAgentStage.Active)))
                return outcome = MediaProcessingState.Superseded;
            Publish(MediaProcessingState.Processing);
            return outcome = await Task.Run(async () =>
            {
                var original = archive.FindAvailableOriginal(authority.Scope, revision);
                if (original is null)
                    return MediaProcessingState.Superseded;
                if (original.Length == 0 || original.Length > ReaderCompressedCopy.MaximumInputBytes)
                    return MediaProcessingState.Failed;
                using var buffer = new MemoryStream((int)original.Length);
                await originals.CopyPublishedRangeAsync(original, 0, original.Length, buffer, cancellation).ConfigureAwait(false);
                return await process(original, buffer.GetBuffer().AsMemory(0, (int)buffer.Length), cancellation).ConfigureAwait(false);
            }, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return outcome = MediaProcessingState.Canceled;
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            return outcome;
        }
        finally
        {
            if (_reports.TryReport(new(attempt, 2, MediaAgentStage.Finished)))
                Publish(outcome);
            _capacity.Release();
        }

        void Publish(MediaProcessingState state)
        {
            lock (_statusGate)
            {
                if (_status.Count >= 128 && !_status.ContainsKey(authority.Scope))
                    _status.Remove(_status.MinBy(row => row.Value.ReportedAt).Key);
                _status[authority.Scope] = new(revision.Value, kind, state, clock.GetUtcNow());
            }
        }
    }

    private static async Task<byte[]> CompressAndVerifyAsync(ReadOnlyMemory<byte> input, CancellationToken cancellation)
    {
        using var output = new MemoryStream();
        await using (var compressor = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            await compressor.WriteAsync(input, cancellation).ConfigureAwait(false);
        output.Position = 0;
        await using var decoder = new GZipStream(output, CompressionMode.Decompress, leaveOpen: true);
        var restored = new byte[input.Length];
        await decoder.ReadExactlyAsync(restored, cancellation).ConfigureAwait(false);
        if (!input.Span.SequenceEqual(restored) || decoder.ReadByte() != -1)
            throw new InvalidDataException("The compressed copy failed round-trip verification.");
        return output.ToArray();
    }
}
