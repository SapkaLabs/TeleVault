namespace TeleVault.Platform;

public enum ArchivePathUse { PrivateLocation, Recovery, Media }

public interface IArchiveFiles
{
    string LocalPath(string path, ArchivePathUse use);
    void ValidateArchiveFolder(string path);
    bool SamePath(string left, string right);
    bool Contains(string root, string path);
    IDisposable PinPrivate(string path, bool create);
    IDisposable PinParentsAndDirectory(string path);
    IPinnedDirectory PinDirectory(string path);
    FileStream OpenFile(string path, FileAccess access, FileShare share, FileMode mode);
    bool TryPublish(string source, string destination, bool replace = false);
    void Lock(FileStream file);
}

public interface IPinnedDirectory : IDisposable
{
    uint Volume { get; }
}
