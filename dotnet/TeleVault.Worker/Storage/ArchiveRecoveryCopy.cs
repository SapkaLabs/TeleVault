using System.Collections.Immutable;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TeleVault.Worker.Storage;

internal static class ArchiveRecoveryCopy
{
    private const string Receipt = "dotnet-recovery-copy.sha256";

    /// <summary>Copies a stopped archive. The caller can select the returned directory after it has verified.</summary>
    internal static string Create(string sourceDirectory, string destinationDirectory, ArchiveIdentity identity,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Local archive recovery requires Windows file semantics.");

        string source = LocalNtfsPath(sourceDirectory);
        string destination = LocalNtfsPath(destinationDirectory);
        if (Contains(source, destination) || Contains(destination, source))
            throw new IOException("Recovery requires a separate destination.");

        string staging = destination + ".copying-" + identity.Value;
        if (Contains(source, staging) || Contains(staging, source))
            throw new IOException("The temporary destination overlaps the source archive.");

        using var sourcePins = new PinnedPath(source);
        using var destinationParent = new PinnedPath(Path.GetDirectoryName(destination)!);
        using var sourceLock = WindowsMediaFiles.OpenFile(
            Path.Combine(source, "writer.lock"), FileAccess.ReadWrite, FileShare.ReadWrite, FileMode.Open);
        sourceLock.Lock(0, 1);

        var files = Inventory(source, cancellationToken);
        string receipt = Fingerprint(files, identity);

        if (Directory.Exists(destination))
        {
            using var existing = new PinnedPath(destination);
            using var existingLock = LockDestination(destination, FileMode.Open);
            VerifyDestination(destination, files, identity, receipt, cancellationToken);
            return destination;
        }

        bool created = !Directory.Exists(staging);
        if (created)
            CreatePrivateDirectory(staging);

        using (var stagingPins = new PinnedPath(staging))
        {
            string receiptPath = Path.Combine(staging, Receipt);
            if (created || !File.Exists(receiptPath) &&
                Directory.EnumerateFileSystemEntries(staging).All(entry => entry.Equals(receiptPath + ".part", StringComparison.Ordinal)))
                WriteReceipt(receiptPath, receipt);

            ConfirmReceipt(receiptPath, receipt);
            using var stagingLock = LockDestination(staging, FileMode.OpenOrCreate);
            if (files.Any(file => file.Name == Path.Combine("media", "media.id")))
            {
                string media = Path.Combine(staging, "media");
                Directory.CreateDirectory(media);
                using var pinnedMedia = WindowsMediaFiles.PinDirectory(media);
                Directory.CreateDirectory(Path.Combine(media, "staging"));
                Directory.CreateDirectory(Path.Combine(media, "originals"));
            }
            foreach (RecoveryFile file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CopyFile(source, staging, file);
            }

            VerifyDestination(staging, files, identity, receipt, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Publishing the directory is the final operation. The active archive locator is owned by the host.
        if (!WindowsMediaFiles.TryPublish(staging, destination))
            throw new IOException("The destination appeared during recovery. Its contents were preserved.");

        return destination;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static FileStream LockDestination(string directory, FileMode mode)
    {
        var file = WindowsMediaFiles.OpenFile(
            Path.Combine(directory, "writer.lock"), FileAccess.ReadWrite, FileShare.ReadWrite, mode);
        try
        {
            file.Lock(0, 1);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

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

    private static bool Contains(string root, string path) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CreatePrivateDirectory(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new IOException("The Windows owner has no account identity.");
        var security = new DirectorySecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(security);
    }

    private static ImmutableArray<RecoveryFile> Inventory(string source, CancellationToken cancellationToken)
    {
        var files = ImmutableArray.CreateBuilder<RecoveryFile>();
        Add("store.id");
        Add("archive.sqlite3");
        Add("archive.sqlite3-wal", optional: true);
        string media = Path.Combine(source, "media");
        if (Directory.Exists(media))
        {
            using var mediaPin = WindowsMediaFiles.PinDirectory(media);
            Add(Path.Combine("media", "media.id"));
            foreach (string category in new[] { "staging", "originals" })
            {
                string relative = Path.Combine("media", category);
                using var categoryPin = WindowsMediaFiles.PinDirectory(Path.Combine(source, relative));
                foreach (string entry in Directory.EnumerateFiles(Path.Combine(source, relative)).Order(StringComparer.Ordinal))
                {
                    var key = new MediaObjectKey(Path.GetFileName(entry));
                    Add(Path.Combine(relative, key.Value));
                }
            }
        }
        return files.ToImmutable();

        void Add(string name, bool optional = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var file = WindowsMediaFiles.OpenFile(Path.Combine(source, name), FileAccess.Read, FileShare.Read, FileMode.Open);
                files.Add(new RecoveryFile(name, file.Length, Convert.ToHexStringLower(SHA256.HashData(file))));
            }
            catch (FileNotFoundException) when (optional) { }
        }
    }

    private static string Fingerprint(ImmutableArray<RecoveryFile> files, ArchiveIdentity identity)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes("1\n" + identity.Value + "\n"));
        foreach (var file in files)
            hash.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{file.Name}\t{file.Length}\t{file.Digest}\n")));

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void CopyFile(string source, string destination, RecoveryFile file)
    {
        string output = Path.Combine(destination, file.Name);
        using var outputPins = new PinnedPath(Path.GetDirectoryName(output)!);
        if (File.Exists(output))
        {
            VerifyFile(output, file);
            return;
        }

        using var inputPins = new PinnedPath(Path.GetDirectoryName(Path.Combine(source, file.Name))!);
        string partial = output + ".part";
        using (var input = WindowsMediaFiles.OpenFile(Path.Combine(source, file.Name), FileAccess.Read, FileShare.Read, FileMode.Open))
        using (var copy = WindowsMediaFiles.OpenFile(partial, FileAccess.ReadWrite, FileShare.None, FileMode.OpenOrCreate))
        {
            copy.SetLength(0);
            input.CopyTo(copy);
            copy.Flush(flushToDisk: true);
        }
        VerifyFile(partial, file);
        if (!WindowsMediaFiles.TryPublish(partial, output))
            VerifyFile(output, file);
    }

    private static void VerifyDestination(string destination, ImmutableArray<RecoveryFile> expected, ArchiveIdentity identity,
        string receipt, CancellationToken cancellationToken)
    {
        ConfirmReceipt(Path.Combine(destination, Receipt), receipt);
        if (!Inventory(destination, cancellationToken).SequenceEqual(expected))
            throw new InvalidDataException("The recovery files no longer match the stopped source archive.");

        SqliteArchiveMetadata.VerifyOfflineSnapshot(destination, identity,
            () => LocalMediaStore.Open(destination, identity, create: false));
    }

    private static void VerifyFile(string path, RecoveryFile expected)
    {
        using var file = WindowsMediaFiles.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
        if (file.Length != expected.Length ||
            Convert.ToHexStringLower(SHA256.HashData(file)) != expected.Digest)
            throw new InvalidDataException("Copied bytes do not match the source archive.");
    }

    private static void WriteReceipt(string path, string receipt)
    {
        string partial = path + ".part";
        using (var file = WindowsMediaFiles.OpenFile(partial, FileAccess.ReadWrite, FileShare.None, FileMode.OpenOrCreate))
        {
            file.SetLength(0);
            file.Write(Encoding.ASCII.GetBytes(receipt));
            file.Flush(flushToDisk: true);
        }
        if (!WindowsMediaFiles.TryPublish(partial, path))
            throw new IOException("The recovery receipt could not be published.");
    }

    private static void ConfirmReceipt(string path, string receipt)
    {
        using var file = WindowsMediaFiles.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
        Span<byte> bytes = stackalloc byte[65];
        if (file.ReadAtLeast(bytes, bytes.Length, false) != 64 || Encoding.ASCII.GetString(bytes[..64]) != receipt)
            throw new InvalidDataException("The destination was prepared for a different archive snapshot.");
    }

    private sealed record RecoveryFile(string Name, long Length, string Digest);

    private sealed class PinnedPath : IDisposable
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
