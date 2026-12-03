using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OriginalRepairOperations(IArchiveMetadata archive, IBinaryStore store)
{
    private readonly SemaphoreSlim _verifier = new(1);

    internal bool Available(Principal principal, AccountArchive scope)
    {
        try { return AccessAdmission.InAccount(principal, scope, () => true, WorkspaceRole.Operator); }
        catch (KeyNotFoundException) { return false; }
    }

    internal async Task<OriginalCheckResult> CheckAsync(Principal principal, AccountArchive scope, ReaderAnchor anchor,
        MediaRevisionId revision, CancellationToken cancellation)
    {
        if (anchor.Chat <= 0 || anchor.Message <= 0 || revision.Value <= 0)
            throw new ArgumentException("Invalid original verification target.");
        using var active = principal.OpenStream();
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(cancellation, active.Revoked);
        var token = admission.Token;
        try
        {
            await _verifier.WaitAsync(token);
            try { return await Task.Run(() => Check(principal, scope, anchor, revision, token), token); }
            finally { _verifier.Release(); }
        }
        catch (OperationCanceledException) when (active.Revoked.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new BrowserAccessExpiredException();
        }
    }

    private OriginalCheckResult Check(Principal principal, AccountArchive scope, ReaderAnchor anchor,
        MediaRevisionId revision, CancellationToken token)
    {
        MediaManifest manifest;
        try
        {
            manifest = InAccount(() => archive.FindOriginalForRepair(scope, anchor, revision)) ??
                throw new KeyNotFoundException("The requested retained original was not found.");
        }
        catch (InvalidDataException)
        {
            return new(OriginalCheckState.IntegrityFailed);
        }
        if (!OriginalOperations.VolumeAvailable(store))
            return new(OriginalCheckState.VolumeUnavailable);

        VerifiedDisplayMetadata? metadata = null;
        OriginalContentIdentity? content = null;
        var state = OriginalCheckState.Verified;
        using var objectUse = store.HoldOriginalObject(manifest.Key);
        try { (metadata, content) = Inspect(manifest, token); }
        catch (FileNotFoundException) { state = OriginalCheckState.MissingObject; }
        catch (Exception error) when (error is DirectoryNotFoundException or DriveNotFoundException)
        { return new(OriginalCheckState.VolumeUnavailable); }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
        { state = OriginalCheckState.IntegrityFailed; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { state = OriginalCheckState.Unreadable; }
        if (state != OriginalCheckState.Verified && !OriginalOperations.VolumeAvailable(store))
            return new(OriginalCheckState.VolumeUnavailable);
        if (state == OriginalCheckState.Unreadable)
            return new(state);

        token.ThrowIfCancellationRequested();
        if (!InAccount(() => archive.RecordOriginalCheck(scope, revision, manifest, metadata,
                state == OriginalCheckState.MissingObject, content)))
            return new(OriginalCheckState.Changed);
        return new(state, metadata is null ? null : manifest.Length, metadata?.Width, metadata?.Height, metadata?.Preview?.Mime());

        T InAccount<T>(Func<T> operation) => AccessAdmission.InAccount(principal, scope, operation, WorkspaceRole.Operator);
    }

    private (VerifiedDisplayMetadata Metadata, OriginalContentIdentity Content) Inspect(MediaManifest manifest, CancellationToken token)
    {
        using var file = store.OpenPublishedOriginal(manifest.Key, manifest.Length);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        byte[] prefix = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            int prefixLength = 0;
            MediaChunk? buffered = null;
            foreach (var chunk in manifest.Chunks)
            {
                token.ThrowIfCancellationRequested();
                file.ReadVerified(chunk, buffer.AsSpan(0, chunk.Length));
                digest.AppendData(buffer.AsSpan(0, chunk.Length));
                buffered = chunk;
                int count = Math.Min(chunk.Length, MediaChunk.MaximumLength - prefixLength);
                buffer.AsSpan(0, count).CopyTo(prefix.AsSpan(prefixLength));
                prefixLength += count;
            }
            var metadata = OriginalDisplayMetadata.Read(prefix.AsSpan(0, prefixLength), manifest.Length, ReadVerifiedBytes);
            return (metadata, new(manifest.Length, ImmutableArray.Create(digest.GetHashAndReset())));

            void ReadVerifiedBytes(long offset, Span<byte> destination)
            {
                while (!destination.IsEmpty)
                {
                    token.ThrowIfCancellationRequested();
                    int count;
                    if (offset < prefixLength)
                    {
                        count = Math.Min(destination.Length, prefixLength - (int)offset);
                        prefix.AsSpan((int)offset, count).CopyTo(destination);
                    }
                    else
                    {
                        if (buffered is null || offset < buffered.Offset || offset - buffered.Offset >= buffered.Length)
                        {
                            int lo = 0, hi = manifest.Chunks.Length - 1;
                            while (lo < hi)
                            {
                                int middle = lo + (hi - lo) / 2;
                                var candidate = manifest.Chunks[middle];
                                if (offset >= candidate.Offset + candidate.Length)
                                    lo = middle + 1;
                                else
                                    hi = middle;
                            }
                            buffered = manifest.Chunks[lo];
                            file.ReadVerified(buffered, buffer.AsSpan(0, buffered.Length));
                        }
                        int start = (int)(offset - buffered.Offset);
                        count = Math.Min(destination.Length, buffered.Length - start);
                        buffer.AsSpan(start, count).CopyTo(destination);
                    }
                    offset += count;
                    destination = destination[count..];
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(prefix, clearArray: true);
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
