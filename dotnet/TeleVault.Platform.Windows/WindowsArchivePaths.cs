using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static class WindowsArchivePaths
{
    internal static string LocalFolder(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Choose an absolute archive folder.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string drive = Path.GetPathRoot(full)!;
        if (drive.Length != 3 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':' || full.Length <= 3)
            throw new IOException("Choose a folder on a local NTFS drive.");

        var volume = new DriveInfo(drive);
        if (volume.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !volume.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a folder on a local NTFS drive.");

        foreach (string variable in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" })
        {
            string? synced = Environment.GetEnvironmentVariable(variable);
            if (synced is not null && Path.IsPathFullyQualified(synced) &&
                Contains(Path.TrimEndingDirectorySeparator(Path.GetFullPath(synced)), full))
                throw new IOException("Choose a private folder outside cloud-synced storage.");
        }
        return full;
    }

    internal static void ValidateArchiveFolder(string directory)
    {
        string program = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        if (Contains(program, directory) || Contains(directory, program))
            throw new IOException("Keep the archive and executable folders separate.");
    }

    internal static bool Contains(string root, string path) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static PinnedPath PinPrivate(string path, bool create)
    {
        if (create && !Directory.Exists(path))
        {
            using var parent = new PinnedPath(Path.GetDirectoryName(path)!);
            using var identity = WindowsIdentity.GetCurrent();
            var owner = identity.User ?? throw InvalidOwner();
            var security = new DirectorySecurity();
            security.SetOwner(owner);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
                InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit,
                PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).Create(security);
        }

        var pins = new PinnedPath(path);
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var owner = identity.User ?? throw InvalidOwner();
            var access = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            var rules = access.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
            if (!access.AreAccessRulesProtected || !owner.Equals(access.GetOwner(typeof(SecurityIdentifier))) ||
                rules.Count != 1 || rules[0] is not FileSystemAccessRule rule ||
                !owner.Equals(rule.IdentityReference) || rule.AccessControlType != AccessControlType.Allow ||
                rule.FileSystemRights != FileSystemRights.FullControl ||
                rule.InheritanceFlags != (InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit) ||
                rule.PropagationFlags != PropagationFlags.None)
                throw InvalidOwner();

            return pins;
        }
        catch
        {
            pins.Dispose();
            throw;
        }
    }

    private static UnauthorizedAccessException InvalidOwner() =>
        new("The archive or application profile must be private to the current Windows user.");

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
