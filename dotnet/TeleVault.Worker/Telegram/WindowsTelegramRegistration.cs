using TeleVault.Platform;
using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

/// <summary>Owns the registration secret and publishes only its revision to the archive.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTelegramRegistration(string profile, SqliteArchiveMetadata archive,
    ISecretProtector protector)
{
    private const int CredentialLength = sizeof(int) + 32;

    internal TelegramApplicationRegistration? Read(long workspace, Guid revision)
    {
        if (archive.ReadTelegramRegistration(workspace) != revision || FileFor(workspace, revision).Read() is not { } bytes)
            return null;
        try
        {
            if (bytes.Length != CredentialLength)
                throw new InvalidDataException("The protected Telegram registration has an invalid length.");

            return new TelegramApplicationRegistration(BinaryPrimitives.ReadInt32LittleEndian(bytes),
                Encoding.ASCII.GetString(bytes.AsSpan(sizeof(int))));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal Guid? TrySave(long workspace, Guid? expected, TelegramApplicationRegistration registration)
    {
        Guid revision = Guid.NewGuid();
        var file = FileFor(workspace, revision);
        Span<byte> bytes = stackalloc byte[CredentialLength];
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes, registration.ApiId);
            Encoding.ASCII.GetBytes(registration.ApiHash, bytes[sizeof(int)..]);
            file.Write(bytes, replace: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }

        bool published = false;
        try
        {
            published = archive.TrySaveTelegramRegistration(workspace, expected, revision);
            if (!published)
                return null;
        }
        finally
        {
            if (!published)
                DeleteUnreferenced(file);
        }

        if (expected is { } previous)
            DeleteUnreferenced(FileFor(workspace, previous));
        return revision;
    }

    private WindowsProtectedTelegramFile FileFor(long workspace, Guid revision)
    {
        var header = new byte[4 + 32 + 16 + sizeof(long)];
        "TVR1"u8.CopyTo(header);
        Encoding.ASCII.GetBytes(archive.Identity.Value, header.AsSpan(4, 32));
        revision.TryWriteBytes(header.AsSpan(36, 16));
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(52), workspace);
        return new WindowsProtectedTelegramFile(profile, "telegram-registration", ".registration", header, protector);
    }

    private static void DeleteUnreferenced(WindowsProtectedTelegramFile file)
    {
        try
        {
            file.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Failure to remove an unused encrypted file cannot change the committed revision.
        }
    }
}
