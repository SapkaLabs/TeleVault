using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static class WindowsArchivePaths
{
    internal static string LocalFolder(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Give the folder as a full path.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static PinnedPath PinFolder(string path, bool create)
    {
        if (create)
            Directory.CreateDirectory(path);
        return new PinnedPath(path);
    }

    internal sealed class PinnedPath : IDisposable
    {
        private readonly Stack<SafeFileHandle> _handles = new();

        internal PinnedPath(string path)
        {
            var directories = new Stack<string>();
            for (DirectoryInfo? parent = new(path); parent is not null; parent = parent.Parent)
                directories.Push(parent.FullName);

            try
            {
                while (directories.TryPop(out string? directory))
                    _handles.Push(WindowsMediaFiles.PinDirectory(directory));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            while (_handles.TryPop(out var handle))
                handle.Dispose();
        }
    }
}
