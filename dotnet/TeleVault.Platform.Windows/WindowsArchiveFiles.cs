using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsArchiveFiles : IArchiveFiles
{
    public string LocalPath(string path) => WindowsArchivePaths.LocalFolder(path);
    public IDisposable PinFolder(string path, bool create) => WindowsArchivePaths.PinFolder(path, create);
    public IPinnedDirectory PinDirectory(string path) => new PinnedDirectory(WindowsMediaFiles.PinDirectory(path));
    public FileStream OpenFile(string path, FileAccess access, FileShare share, FileMode mode) =>
        WindowsMediaFiles.OpenFile(path, access, share, mode);
    public bool TryPublish(string source, string destination, bool replace = false) =>
        WindowsMediaFiles.TryPublish(source, destination, replace);
    public void Lock(FileStream file) => file.Lock(0, 1);

    private sealed class PinnedDirectory(SafeFileHandle handle) : IPinnedDirectory
    {
        public uint Volume => WindowsMediaFiles.Volume(handle);

        public void Dispose() => handle.Dispose();
    }
}
