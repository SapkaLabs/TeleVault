namespace TeleVault.Platform;

public interface IArchiveFiles
{
    string LocalPath(string path);
    /// <summary>Holds the folder and its parents open so they cannot be renamed or replaced while in use.</summary>
    IDisposable PinFolder(string path, bool create);
    IPinnedDirectory PinDirectory(string path);
    FileStream OpenFile(string path, FileAccess access, FileShare share, FileMode mode);
    bool TryPublish(string source, string destination, bool replace = false);
    void Lock(FileStream file);
}

public interface IPinnedDirectory : IDisposable
{
    uint Volume { get; }
}
