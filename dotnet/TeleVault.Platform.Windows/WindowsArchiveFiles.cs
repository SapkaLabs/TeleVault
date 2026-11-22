using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsArchiveFiles : IArchiveFiles
{
    public string LocalPath(string path, ArchivePathUse use) => use switch
    {
        ArchivePathUse.PrivateLocation => WindowsArchivePaths.LocalFolder(path),
        ArchivePathUse.Recovery => LocalNtfsPath(path),
        ArchivePathUse.Media => LocalMediaPath(path),
        _ => throw new ArgumentOutOfRangeException(nameof(use)),
    };

    public void ValidateArchiveFolder(string path) => WindowsArchivePaths.ValidateArchiveFolder(path);
    public bool SamePath(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
    public bool Contains(string root, string path) => WindowsArchivePaths.Contains(root, path);
    public IDisposable PinPrivate(string path, bool create) => WindowsArchivePaths.PinPrivate(path, create);
    public IDisposable PinParentsAndDirectory(string path) => new WindowsArchivePaths.PinnedPath(path);
    public IPinnedDirectory PinDirectory(string path) => new PinnedDirectory(WindowsMediaFiles.PinDirectory(path));
    public FileStream OpenFile(string path, FileAccess access, FileShare share, FileMode mode) =>
        WindowsMediaFiles.OpenFile(path, access, share, mode);
    public bool TryPublish(string source, string destination, bool replace = false) =>
        WindowsMediaFiles.TryPublish(source, destination, replace);
    public void Lock(FileStream file) => file.Lock(0, 1);

    private static string LocalNtfsPath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string drive = Path.GetPathRoot(full)!;
        if (drive.Length != 3 || full.Equals(drive, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a folder on a local NTFS drive.");

        var volume = new DriveInfo(drive);
        if (volume.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !volume.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a folder on a local NTFS drive.");

        return full;
    }

    private static string LocalMediaPath(string path)
    {
        string root = Path.GetFullPath(path);
        string drive = Path.GetPathRoot(root) ?? throw new IOException("Expected a local archive drive.");
        if (drive.Length != 3 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':' || drive[2] != '\\')
            throw new IOException("Expected a local archive drive.");

        var volume = new DriveInfo(drive);
        if (volume.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !volume.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The Windows media store requires a local NTFS drive.");
        return root;
    }

    private sealed class PinnedDirectory(SafeFileHandle handle) : IPinnedDirectory
    {
        public uint Volume => WindowsMediaFiles.Volume(handle);

        public void Dispose() => handle.Dispose();
    }
}
