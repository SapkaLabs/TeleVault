using System.Buffers;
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
        if (!VolumeAvailable())
            return new(OriginalCheckState.VolumeUnavailable);

        VerifiedDisplayMetadata? metadata = null;
        var state = OriginalCheckState.Verified;
        try { metadata = Inspect(manifest, token); }
        catch (FileNotFoundException) { state = OriginalCheckState.MissingObject; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            state = OriginalCheckState.IntegrityFailed;
        }
        if (state != OriginalCheckState.Verified && !VolumeAvailable())
            return new(OriginalCheckState.VolumeUnavailable);

        token.ThrowIfCancellationRequested();
        if (!InAccount(() => archive.RecordOriginalCheck(scope, revision, manifest, metadata)))
            return new(OriginalCheckState.Changed);
        return new(state, metadata is null ? null : manifest.Length, metadata?.Width, metadata?.Height, metadata?.Preview?.Mime());

        T InAccount<T>(Func<T> operation) => AccessAdmission.InAccount(principal, scope, operation, WorkspaceRole.Operator);
    }

    private bool VolumeAvailable()
    {
        try { _ = store.AvailableBytes; return true; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private VerifiedDisplayMetadata Inspect(MediaManifest manifest, CancellationToken token)
    {
        using var file = store.OpenPublishedOriginal(manifest.Key, manifest.Length);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        byte[] prefix = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
        try
        {
            int prefixLength = 0;
            foreach (var chunk in manifest.Chunks)
            {
                token.ThrowIfCancellationRequested();
                file.ReadVerified(chunk, buffer.AsSpan(0, chunk.Length));
                int count = Math.Min(chunk.Length, MediaChunk.MaximumLength - prefixLength);
                buffer.AsSpan(0, count).CopyTo(prefix.AsSpan(prefixLength));
                prefixLength += count;
            }
            return OriginalDisplayMetadata.Read(prefix.AsSpan(0, prefixLength));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(prefix, clearArray: true);
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
