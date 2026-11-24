using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OriginalOperations(IArchiveMetadata archive, IBinaryStore store)
{
    internal OriginalReference? Locate(Principal principal, AccountArchive scope, MediaRevisionId revision, ReaderAnchor? attachment = null) =>
        AccessAdmission.InAccount(principal, scope, () => archive.ReadReaderOriginal(scope, revision, attachment) is { } original
            ? new OriginalReference(scope, revision, original)
            : null);

    internal OpenOriginal Open(Principal principal, OriginalReference reference)
    {
        AccessAdmission.InAccount(principal, reference.Scope, () => true);
        try
        {
            return new OpenOriginal(store.OpenPublishedOriginal(reference.Original.Key, reference.Original.Length), reference, archive);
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
            AccessAdmission.InAccount(principal, reference.Scope, () =>
            {
                archive.MarkOriginalDamaged(reference.Scope, reference.Revision, missing);
                return true;
            });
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

    internal sealed record OriginalReference(AccountArchive Scope, MediaRevisionId Revision, ReaderOriginal Original);

    internal sealed class OpenOriginal(IPublishedOriginal file, OriginalReference reference, IArchiveMetadata archive) : IDisposable
    {
        internal string? ManagedPath => (file as ILocalPublishedOriginal)?.ManagedPath;

        internal MediaChunk ReadBlock(Principal principal, long offset, Span<byte> buffer)
        {
            try
            {
                var chunk = AccessAdmission.InAccount(principal, reference.Scope,
                    () => archive.ReadReaderOriginalChunk(reference.Scope, reference.Revision, reference.Original, offset));
                file.ReadVerified(chunk, buffer);
                AccessAdmission.InAccount(principal, reference.Scope, () => true);
                return chunk;
            }
            catch (Exception error) when (error is FileNotFoundException or EndOfStreamException or InvalidDataException)
            {
                AccessAdmission.InAccount(principal, reference.Scope, () =>
                {
                    archive.MarkOriginalDamaged(reference.Scope, reference.Revision);
                    return true;
                });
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
