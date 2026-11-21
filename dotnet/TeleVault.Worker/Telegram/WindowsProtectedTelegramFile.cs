using System.Runtime.Versioning;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

[SupportedOSPlatform("windows")]
internal sealed class WindowsProtectedTelegramFile(string profile, string directory, string suffix, byte[] header)
{
    private readonly string _directory = Path.Combine(profile, directory);
    private readonly string _name = Convert.ToHexStringLower(SHA256.HashData(header)) + suffix;

    internal byte[]? Read()
    {
        using var profilePath = WindowsArchivePaths.PinPrivate(profile, create: false);
        try
        {
            using var storage = WindowsArchivePaths.PinPrivate(_directory, create: false);
            using var file = WindowsMediaFiles.OpenFile(Path.Combine(_directory, _name),
                FileAccess.Read, FileShare.Read, FileMode.Open);
            var encrypted = new byte[checked((int)file.Length)];
            file.ReadExactly(encrypted);
            byte[] payload = ProtectedData.Unprotect(encrypted, header, DataProtectionScope.CurrentUser);
            try
            {
                if (payload.Length <= header.Length || !payload.AsSpan(0, header.Length).SequenceEqual(header))
                    throw new InvalidDataException("The protected Telegram file belongs to a different authorization.");
                return payload[header.Length..];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(payload);
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal void Write(ReadOnlySpan<byte> content, bool replace, Action? beforePublish = null)
    {
        if (content.IsEmpty)
            throw new InvalidDataException("The protected Telegram file cannot be empty.");

        byte[] payload = new byte[checked(header.Length + content.Length)];
        byte[] encrypted;
        try
        {
            header.CopyTo(payload, 0);
            content.CopyTo(payload.AsSpan(header.Length));
            encrypted = ProtectedData.Protect(payload, header, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }

        using var profilePath = WindowsArchivePaths.PinPrivate(profile, create: false);
        using var storage = WindowsArchivePaths.PinPrivate(_directory, create: true);
        string temporary = Path.Combine(_directory, $".{Guid.NewGuid():N}.pending");
        var file = WindowsMediaFiles.OpenFile(temporary, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew);
        try
        {
            using (file)
            {
                file.Write(encrypted);
                file.Flush(flushToDisk: true);
            }
            beforePublish?.Invoke();
            if (!WindowsMediaFiles.TryPublish(temporary, Path.Combine(_directory, _name), replace))
                throw new IOException("The protected Telegram file could not be published.");
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal void Delete()
    {
        using var profilePath = WindowsArchivePaths.PinPrivate(profile, create: false);
        try
        {
            using var storage = WindowsArchivePaths.PinPrivate(_directory, create: false);
            File.Delete(Path.Combine(_directory, _name));
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
