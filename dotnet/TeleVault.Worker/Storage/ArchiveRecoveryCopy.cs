using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using TeleVault.Platform;

namespace TeleVault.Worker.Storage;

internal sealed class ArchiveRecoveryCopy(IArchiveFiles files, IArchiveWriterLease lease,
    IArchiveMetadataProvider metadata)
{
    private const string Receipt = "dotnet-recovery-copy.sha256";

    /// <summary>Copies a stopped archive. The caller can select the returned directory after it has verified.</summary>
    internal string Create(string sourceDirectory, string destinationDirectory, ArchiveIdentity identity,
        CancellationToken cancellationToken = default, IProgress<ArchiveMovePhase>? progress = null)
    {
        string source = files.LocalPath(sourceDirectory, ArchivePathUse.Recovery);
        string destination = files.LocalPath(destinationDirectory, ArchivePathUse.Recovery);
        if (files.Contains(source, destination) || files.Contains(destination, source))
            throw new IOException("Recovery requires a separate destination.");

        string staging = destination + ".copying-" + identity.Value;
        if (files.Contains(source, staging) || files.Contains(staging, source))
            throw new IOException("The temporary destination overlaps the source archive.");

        using var identityLease = lease.Acquire(identity);
        using var sourcePins = files.PinParentsAndDirectory(source);
        using var destinationParent = files.PinParentsAndDirectory(Path.GetDirectoryName(destination)!);
        using var sourceLock = files.OpenFile(
            Path.Combine(source, "writer.lock"), FileAccess.ReadWrite, FileShare.ReadWrite, FileMode.Open);
        files.Lock(sourceLock);

        var inventory = Inventory(source, cancellationToken);
        string receipt = Fingerprint(inventory, identity);

        if (Directory.Exists(destination))
        {
            progress?.Report(ArchiveMovePhase.Verifying);
            using var existing = files.PinPrivate(destination, create: false);
            using var existingLock = LockDestination(destination, FileMode.Open);
            VerifyDestination(destination, inventory, identity, receipt, cancellationToken);
            return destination;
        }

        bool created = !Directory.Exists(staging);
        using (var stagingPins = files.PinPrivate(staging, create: true))
        {
            string receiptPath = Path.Combine(staging, Receipt);
            if (created || !File.Exists(receiptPath) &&
                Directory.EnumerateFileSystemEntries(staging).All(entry => entry.Equals(receiptPath + ".part", StringComparison.Ordinal)))
                WriteReceipt(receiptPath, receipt);

            ConfirmReceipt(receiptPath, receipt);
            using var stagingLock = LockDestination(staging, FileMode.OpenOrCreate);
            if (inventory.Any(file => file.Name == Path.Combine("media", "media.id")))
            {
                string media = Path.Combine(staging, "media");
                Directory.CreateDirectory(media);
                using var pinnedMedia = files.PinDirectory(media);
                Directory.CreateDirectory(Path.Combine(media, "staging"));
                Directory.CreateDirectory(Path.Combine(media, "originals"));
            }
            progress?.Report(ArchiveMovePhase.Copying);
            foreach (RecoveryFile file in inventory)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CopyFile(source, staging, file, cancellationToken);
            }

            progress?.Report(ArchiveMovePhase.Verifying);
            VerifyDestination(staging, inventory, identity, receipt, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Publishing the directory is the final operation. The active archive locator is owned by the host.
        if (!files.TryPublish(staging, destination))
            throw new IOException("The destination appeared during recovery. Its contents were preserved.");

        return destination;
    }

    private FileStream LockDestination(string directory, FileMode mode)
    {
        var file = files.OpenFile(
            Path.Combine(directory, "writer.lock"), FileAccess.ReadWrite, FileShare.ReadWrite, mode);
        try
        {
            files.Lock(file);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private ImmutableArray<RecoveryFile> Inventory(string source, CancellationToken cancellationToken)
    {
        var inventory = ImmutableArray.CreateBuilder<RecoveryFile>();
        Add("store.id");
        Add("archive.sqlite3");
        Add("archive.sqlite3-wal", optional: true);
        string media = Path.Combine(source, "media");
        if (Directory.Exists(media))
        {
            using var mediaPin = files.PinDirectory(media);
            Add(Path.Combine("media", "media.id"));
            foreach (string category in new[] { "staging", "originals" })
            {
                string relative = Path.Combine("media", category);
                using var categoryPin = files.PinDirectory(Path.Combine(source, relative));
                foreach (string entry in Directory.EnumerateFiles(Path.Combine(source, relative)).Order(StringComparer.Ordinal))
                {
                    var key = new MediaObjectKey(Path.GetFileName(entry));
                    Add(Path.Combine(relative, key.Value));
                }
            }
        }
        return inventory.ToImmutable();

        void Add(string name, bool optional = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var file = files.OpenFile(Path.Combine(source, name), FileAccess.Read, FileShare.Read, FileMode.Open);
                inventory.Add(new RecoveryFile(name, file.Length, Convert.ToHexStringLower(SHA256.HashData(file))));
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

    private void CopyFile(string source, string destination, RecoveryFile file, CancellationToken cancellationToken)
    {
        string output = Path.Combine(destination, file.Name);
        using var outputPins = files.PinParentsAndDirectory(Path.GetDirectoryName(output)!);
        if (File.Exists(output))
        {
            VerifyFile(output, file);
            return;
        }

        using var inputPins = files.PinParentsAndDirectory(Path.GetDirectoryName(Path.Combine(source, file.Name))!);
        string partial = output + ".part";
        using (var input = files.OpenFile(Path.Combine(source, file.Name), FileAccess.Read, FileShare.Read, FileMode.Open))
        using (var copy = files.OpenFile(partial, FileAccess.ReadWrite, FileShare.None, FileMode.OpenOrCreate))
        {
            copy.SetLength(0);
            input.CopyToAsync(copy, cancellationToken).GetAwaiter().GetResult();
            copy.Flush(flushToDisk: true);
        }
        VerifyFile(partial, file);
        if (!files.TryPublish(partial, output))
            VerifyFile(output, file);
    }

    private void VerifyDestination(string destination, ImmutableArray<RecoveryFile> expected, ArchiveIdentity identity,
        string receipt, CancellationToken cancellationToken)
    {
        ConfirmReceipt(Path.Combine(destination, Receipt), receipt);
        if (!Inventory(destination, cancellationToken).SequenceEqual(expected))
            throw new InvalidDataException("The recovery files no longer match the stopped source archive.");

        metadata.VerifyOfflineSnapshot(destination, identity,
            () => LocalMediaStore.Open(destination, identity, create: false, files));
    }

    private void VerifyFile(string path, RecoveryFile expected)
    {
        using var file = files.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
        if (file.Length != expected.Length ||
            Convert.ToHexStringLower(SHA256.HashData(file)) != expected.Digest)
            throw new InvalidDataException("Copied bytes do not match the source archive.");
    }

    private void WriteReceipt(string path, string receipt)
    {
        string partial = path + ".part";
        using (var file = files.OpenFile(partial, FileAccess.ReadWrite, FileShare.None, FileMode.OpenOrCreate))
        {
            file.SetLength(0);
            file.Write(Encoding.ASCII.GetBytes(receipt));
            file.Flush(flushToDisk: true);
        }
        if (!files.TryPublish(partial, path))
            throw new IOException("The recovery receipt could not be published.");
    }

    private void ConfirmReceipt(string path, string receipt)
    {
        using var file = files.OpenFile(path, FileAccess.Read, FileShare.Read, FileMode.Open);
        Span<byte> bytes = stackalloc byte[65];
        if (file.ReadAtLeast(bytes, bytes.Length, false) != 64 || Encoding.ASCII.GetString(bytes[..64]) != receipt)
            throw new InvalidDataException("The destination was prepared for a different archive snapshot.");
    }

    private sealed record RecoveryFile(string Name, long Length, string Digest);
}
