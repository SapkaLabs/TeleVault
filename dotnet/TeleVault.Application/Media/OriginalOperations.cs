using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OriginalOperations(IArchiveMetadata archive, IBinaryStore store)
{
    private const WorkspaceRole OriginalAccess = WorkspaceRole.Operator;

    internal OriginalReference? Locate(Principal principal, AccountArchive scope, MediaRevisionId revision, ReaderAnchor? attachment = null) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderOriginal(scope, revision, attachment) is { } original
            ? new OriginalReference(scope, revision, original, attachment)
            : null, OriginalAccess);

    internal OpenOriginal Open(Principal principal, OriginalReference reference) =>
        OpenCurrent(principal, reference, refresh: true);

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

internal sealed class OriginalIntegrityException(ArchiveJobCondition fault = ArchiveJobCondition.IntegrityRepair) : IOException
{
    internal ArchiveJobCondition Fault => fault;
}
