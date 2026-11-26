using System.Security.Cryptography;
using System.Text;
using TeleVault.Platform;

namespace TeleVault.Worker.Storage;

internal sealed class NativeExportRecovery(string secrets, ArchiveIdentity archive, ISecretProtector protector, IArchiveFiles files)
{
    private const string MarkerPrefix = "native-export-";
    private const string MarkerSuffix = ".pending";
    private const int MaximumMarkerBytes = 256 * 1024;

    internal PendingCopy Track(string destination)
    {
        using var pin = files.PinFolder(secrets, create: true);
        var markerId = Guid.NewGuid();
        var copyId = Guid.NewGuid();
        var pending = new PendingCopy(Marker(markerId), Temporary(destination, copyId));
        byte[] payload = [.. copyId.ToByteArray(), .. Encoding.UTF8.GetBytes(destination)];
        try
        {
            byte[] encrypted = protector.Protect(payload, Binding(markerId));
            if (encrypted.Length is <= 0 or > MaximumMarkerBytes)
                throw new IOException("Could not record the temporary export file.");
            using var file = files.OpenFile(pending.Marker, FileAccess.Write, FileShare.None, FileMode.CreateNew);
            file.Write(encrypted);
            file.Flush(flushToDisk: true);
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
        return pending;
    }

    internal void Recover()
    {
        if (!Directory.Exists(secrets))
            return;
        using var pin = files.PinFolder(secrets, create: false);
        foreach (var marker in Directory.EnumerateFiles(secrets, $"{MarkerPrefix}*{MarkerSuffix}"))
        {
            string name = Path.GetFileNameWithoutExtension(marker);
            if (!Guid.TryParseExact(name.AsSpan(MarkerPrefix.Length), "N", out var markerId))
                continue;
            try
            {
                var pending = Read(marker, markerId);
                if (pending is null)
                    continue;
                using var destination = files.PinFolder(Path.GetDirectoryName(pending.Temporary)!, create: false);
                pending.Discard();
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException or
                ArgumentException or CryptographicException)
            {
                // Keep the marker when a destination is detached or a different Windows profile opens the archive.
            }
        }
    }

    private PendingCopy? Read(string marker, Guid markerId)
    {
        byte[] ciphertext;
        using (var file = files.OpenFile(marker, FileAccess.Read, FileShare.Read, FileMode.Open))
        {
            if (file.Length is <= 0 or > MaximumMarkerBytes)
                return null;
            ciphertext = new byte[(int)file.Length];
            file.ReadExactly(ciphertext);
        }
        byte[] payload = protector.Unprotect(ciphertext, Binding(markerId));
        try
        {
            if (payload.Length <= 16)
                return null;
            string destination = Encoding.UTF8.GetString(payload.AsSpan(16));
            if (!Path.IsPathFullyQualified(destination))
                return null;
            return new(marker, Temporary(files.LocalPath(destination), new Guid(payload.AsSpan(0, 16))));
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    private byte[] Binding(Guid markerId) => Encoding.UTF8.GetBytes($"TeleVault native export v1:{archive.Value}:{markerId:N}");
    private string Marker(Guid id) => Path.Combine(secrets, $"{MarkerPrefix}{id:N}{MarkerSuffix}");
    private static string Temporary(string destination, Guid id) => Path.Combine(destination, $".televault-export-{id:N}.partial");

    internal sealed record PendingCopy(string Marker, string Temporary)
    {
        internal void Discard()
        {
            File.Delete(Temporary);
            Forget();
        }

        internal void Forget()
        {
            try { File.Delete(Marker); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Startup can retry removal after the destination has been published or discarded.
            }
        }
    }
}
