using TeleVault.Worker.Storage;

namespace TeleVault.Platform;

public interface IArchiveLocation
{
    string? SelectedDirectory { get; }
    void CopyArchive(string destination, bool select);
    void MoveArchive(string destination, IProgress<ArchiveMovePhase> progress, CancellationToken cancellationToken);
    void RestoreArchive(string sourceDirectory, string destination);
}
