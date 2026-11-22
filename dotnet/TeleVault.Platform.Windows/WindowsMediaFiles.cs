using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Platform.Windows;

internal static class WindowsMediaFiles
{
    private const uint Read = 0x80000000;
    private const uint Write = 0x40000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint MoveReplaceExisting = 0x00000001;
    private const uint MoveWriteThrough = 0x00000008;

    internal static SafeFileHandle PinDirectory(string path) =>
        Open(path, Read, FileShare.ReadWrite, FileMode.Open, directory: true);

    internal static FileStream OpenFile(string path, FileAccess access, FileShare share, FileMode mode)
    {
        uint desired = access == FileAccess.Read ? Read : Read | Write;
        var handle = Open(path, desired, share, mode, directory: false);
        try
        {
            return new FileStream(handle, access);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static uint Volume(SafeFileHandle handle) => Information(handle).VolumeSerial;

    internal static bool TryPublish(string source, string destination, bool replace = false)
    {
        if (MoveFileEx(ExtendedPath(source), ExtendedPath(destination), MoveWriteThrough | (replace ? MoveReplaceExisting : 0)))
            return true;

        int error = Marshal.GetLastPInvokeError();
        return error is 80 or 183 ? false : throw FileError(error);
    }

    private static SafeFileHandle Open(string path, uint desired, FileShare share, FileMode mode, bool directory)
    {
        uint flags = OpenReparsePoint | (directory ? BackupSemantics : 0);
        SafeFileHandle handle = CreateFile(ExtendedPath(path), desired, share, IntPtr.Zero, mode, flags, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw directory && error is 2 or 3
                ? new DirectoryNotFoundException("A Windows archive directory is unavailable.")
                : FileError(error);
        }
        try
        {
            FileInformation metadata = Information(handle);
            if (metadata.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                metadata.Attributes.HasFlag(FileAttributes.Directory) != directory ||
                !directory && metadata.NumberOfLinks != 1)
                throw new InvalidDataException("The media store contains a redirected or multiply linked entry.");

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static FileInformation Information(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out FileInformation information))
            throw FileError(Marshal.GetLastPInvokeError());

        return information;
    }

    private static string ExtendedPath(string path) => @"\\?\" + path;

    private static IOException FileError(int error)
    {
        return error switch
        {
            2 => new FileNotFoundException("A media store file is missing."),
            3 => new DirectoryNotFoundException("A media store directory is missing."),
            _ => new IOException(new Win32Exception(error).Message, unchecked((int)(0x80070000 | (uint)error)))
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal FileAttributes Attributes;
        private System.Runtime.InteropServices.ComTypes.FILETIME _creationTime;
        private System.Runtime.InteropServices.ComTypes.FILETIME _accessTime;
        private System.Runtime.InteropServices.ComTypes.FILETIME _writeTime;
        internal uint VolumeSerial;
        private uint _sizeHigh;
        private uint _sizeLow;
        internal uint NumberOfLinks;
        private uint _indexHigh;
        private uint _indexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, FileShare sharing, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string source, string destination, uint flags);
}
