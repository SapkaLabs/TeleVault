using System.Buffers;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OriginalOperations(IArchiveMetadata archive, IBinaryStore store)
{
    private const WorkspaceRole OriginalAccess = WorkspaceRole.Operator;
    internal const int AssistantByteLimit = 1024 * 1024;

    internal OriginalReference? Locate(Principal principal, AccountArchive scope, MediaRevisionId revision, ReaderAnchor? attachment = null) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderOriginal(scope, revision, attachment) is { } original
            ? new OriginalReference(scope, revision, original, attachment)
            : null, OriginalAccess);

    internal OpenOriginal Open(Principal principal, OriginalReference reference) =>
        OpenCurrent(principal, reference, refresh: true);

    internal AssistantOriginal? ReadForAssistant(Principal principal, AccountArchive scope, ReaderAnchor attachment,
        long observation, MediaRevisionId revision, long? offset, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var original = AccessAdmission.InChat(principal, scope, attachment.Chat, () =>
            archive.ReadReaderOriginal(scope, revision, attachment, observation));
        if (original is null)
            return null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            using var file = store.OpenPublishedOriginal(original.Key, original.Length);
            cancellation.ThrowIfCancellationRequested();
            if (offset is not { } start)
                return new AssistantOriginal(original.FileName, original.Length, null);

            if (start < 0 || start > original.Length || start != 0 && start == original.Length)
                throw new ArgumentException("Invalid original offset.");
            var bytes = new byte[(int)Math.Min(original.Length - start, AssistantByteLimit)];
            var buffer = ArrayPool<byte>.Shared.Rent(MediaChunk.MaximumLength);
            try
            {
                for (int written = 0; written < bytes.Length;)
                {
                    long position = start + written;
                    var chunk = archive.ReadReaderOriginalChunk(scope, revision, original, position);
                    cancellation.ThrowIfCancellationRequested();
                    file.ReadVerified(chunk, buffer);
                    int skip = (int)(position - chunk.Offset);
                    int count = Math.Min(chunk.Length - skip, bytes.Length - written);
                    buffer.AsSpan(skip, count).CopyTo(bytes.AsSpan(written));
                    written += count;
                }
                cancellation.ThrowIfCancellationRequested();
                return new AssistantOriginal(original.FileName, original.Length, bytes);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // An MCP read cannot change the archive's media or repair state.
            return null;
        }
    }

    private OpenOriginal OpenCurrent(Principal principal, OriginalReference reference, bool refresh) => Open(principal, reference,
        offset => archive.ReadReaderOriginalChunk(reference.Scope, reference.Revision, reference.Original, offset),
        refresh ? () => Locate(principal, reference.Scope, reference.Revision, reference.Attachment) : null);

    internal OpenOriginal OpenForExport(Principal principal, AccountArchive scope, MediaRevisionId recording, ChatExportOriginal snapshot) =>
        Open(principal, new(scope, recording, snapshot.Metadata), snapshot.ReadChunk);

    private OpenOriginal Open(Principal principal, OriginalReference reference, Func<long, MediaChunk> readChunk,
        Func<OriginalReference?>? refresh = null)
    {
        AccessAdmission.InAccount(principal, reference.Scope, () => true, OriginalAccess);
        try
        {
            return new OpenOriginal(store.OpenPublishedOriginal(reference.Original.Key, reference.Original.Length), reference, archive, readChunk);
        }
        catch (Exception error) when (error is DirectoryNotFoundException or DriveNotFoundException)
        {
            throw new OriginalIntegrityException(ArchiveJobCondition.StorageMissing);
        }
        catch (Exception error) when (error is FileNotFoundException or InvalidDataException)
        {
            if (!VolumeAvailable(store))
                throw new OriginalIntegrityException(ArchiveJobCondition.StorageMissing);
            bool missing = error is FileNotFoundException;
            if (missing && refresh?.Invoke() is { } moved && moved.Original.Key != reference.Original.Key &&
                moved.Original.Length == reference.Original.Length)
                return OpenCurrent(principal, moved, refresh: false);
            AccessAdmission.InAccount(principal, reference.Scope, () =>
            {
                archive.MarkOriginalDamaged(reference.Scope, reference.Revision, missing, reference.Original);
                return true;
            }, OriginalAccess);
            throw new OriginalIntegrityException(missing ? ArchiveJobCondition.OriginalMissing : ArchiveJobCondition.IntegrityRepair);
        }
    }

    internal static bool VolumeAvailable(IBinaryStore store)
    {
        try { _ = store.AvailableBytes; return true; }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal sealed record OriginalReference(AccountArchive Scope, MediaRevisionId Revision, ReaderOriginal Original, ReaderAnchor? Attachment = null);

    internal sealed class OpenOriginal(IPublishedOriginal file, OriginalReference reference, IArchiveMetadata archive,
        Func<long, MediaChunk> readChunk) : IDisposable
    {
        internal string? ManagedPath => (file as ILocalPublishedOriginal)?.ManagedPath;

        internal MediaChunk ReadBlock(Principal principal, long offset, Span<byte> buffer)
        {
            try
            {
                var chunk = AccessAdmission.InAccount(principal, reference.Scope, () => readChunk(offset), OriginalAccess);
                file.ReadVerified(chunk, buffer);
                AccessAdmission.InAccount(principal, reference.Scope, () => true, OriginalAccess);
                return chunk;
            }
            catch (Exception error) when (error is FileNotFoundException or EndOfStreamException or InvalidDataException)
            {
                AccessAdmission.InAccount(principal, reference.Scope, () =>
                {
                    archive.MarkOriginalDamaged(reference.Scope, reference.Revision, expected: reference.Original);
                    return true;
                }, OriginalAccess);
                throw new OriginalIntegrityException();
            }
        }

        public void Dispose() => file.Dispose();
    }
}

internal sealed record AssistantOriginal(string? Filename, long Length, byte[]? Bytes);

internal sealed class OriginalIntegrityException(ArchiveJobCondition fault = ArchiveJobCondition.IntegrityRepair) : IOException
{
    internal ArchiveJobCondition Fault => fault;
}
