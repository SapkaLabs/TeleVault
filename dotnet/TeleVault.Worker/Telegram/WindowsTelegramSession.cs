using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramSessionOwner(
    ArchiveIdentity Archive, AccountArchive Account, Guid RegistrationRevision, long Generation);

/// <summary>Persists the client's actual session bytes under one Windows profile and account generation.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTelegramSession
{
    private const int HeaderLength = 4 + 32 + 16 + 3 * sizeof(long);
    private readonly string _profile;
    private readonly TelegramSessionOwner _owner;
    private readonly Func<TelegramSessionOwner, bool> _isCurrent;
    private readonly byte[] _header;
    private readonly string _name;
    private readonly object _gate = new();
    private Exception? _saveFailure;

    internal WindowsTelegramSession(string profile, TelegramSessionOwner owner,
        Func<TelegramSessionOwner, bool> isCurrent)
    {
        _profile = profile;
        _owner = owner;
        _isCurrent = isCurrent;
        _header = CreateHeader(owner);
        _name = Convert.ToHexStringLower(SHA256.HashData(_header)) + ".session";
    }

    internal byte[]? Load()
    {
        lock (_gate)
        {
            RequireCurrentOwner();
            using var profile = WindowsArchivePaths.PinPrivate(_profile, create: false);
            string directory = Path.Combine(_profile, "telegram-sessions");
            try
            {
                using var storage = WindowsArchivePaths.PinPrivate(directory, create: false);
                using var file = WindowsMediaFiles.OpenFile(Path.Combine(directory, _name),
                    FileAccess.Read, FileShare.Read, FileMode.Open);
                var encrypted = new byte[checked((int)file.Length)];
                file.ReadExactly(encrypted);
                byte[] payload = ProtectedData.Unprotect(encrypted, _header, DataProtectionScope.CurrentUser);
                try
                {
                    if (payload.Length <= HeaderLength || !payload.AsSpan(0, HeaderLength).SequenceEqual(_header))
                        throw new InvalidDataException("The Telegram session belongs to a different authorization.");
                    return payload[HeaderLength..];
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(payload);
                }
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }
    }

    /// <summary>The client serializer may swallow a callback exception. Check the latch before publishing success.</summary>
    internal void Save(byte[] session)
    {
        lock (_gate)
        {
            ThrowIfSaveFailed();
            try
            {
                RequireCurrentOwner();
                if (session.Length == 0)
                    throw new InvalidDataException("The Telegram client supplied an empty session.");
                byte[] payload = new byte[checked(HeaderLength + session.Length)];
                byte[] encrypted;
                try
                {
                    _header.CopyTo(payload, 0);
                    session.CopyTo(payload, HeaderLength);
                    encrypted = ProtectedData.Protect(payload, _header, DataProtectionScope.CurrentUser);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(payload);
                }

                using var profile = WindowsArchivePaths.PinPrivate(_profile, create: false);
                string directory = Path.Combine(_profile, "telegram-sessions");
                using var storage = WindowsArchivePaths.PinPrivate(directory, create: true);
                string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.pending");
                var file = WindowsMediaFiles.OpenFile(temporary, FileAccess.ReadWrite, FileShare.None, FileMode.CreateNew);
                try
                {
                    using (file)
                    {
                        file.Write(encrypted);
                        file.Flush(flushToDisk: true);
                    }
                    RequireCurrentOwner();
                    if (!WindowsMediaFiles.TryPublish(temporary, Path.Combine(directory, _name), replace: true))
                        throw new IOException("The protected Telegram session could not be published.");
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException)
            {
                Volatile.Write(ref _saveFailure, error);
                throw;
            }
        }
    }

    internal void ThrowIfSaveFailed()
    {
        if (Volatile.Read(ref _saveFailure) is { } error)
            throw new IOException("The protected Telegram session could not be saved.", error);
    }

    private void RequireCurrentOwner()
    {
        if (!_isCurrent(_owner))
            throw new IOException("The Telegram authorization generation is stale.");
    }

    private static byte[] CreateHeader(TelegramSessionOwner owner)
    {
        var header = new byte[HeaderLength];
        "TVS1"u8.CopyTo(header);
        Encoding.ASCII.GetBytes(owner.Archive.Value.AsSpan(), header.AsSpan(4, 32));
        owner.RegistrationRevision.TryWriteBytes(header.AsSpan(36, 16));
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(52), owner.Account.WorkspaceId);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(60), owner.Account.AccountId);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(68), owner.Generation);
        return header;
    }
}
