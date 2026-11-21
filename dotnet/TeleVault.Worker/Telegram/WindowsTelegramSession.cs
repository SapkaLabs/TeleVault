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
    private readonly TelegramSessionOwner _owner;
    private readonly Func<TelegramSessionOwner, bool> _isCurrent;
    private readonly WindowsProtectedTelegramFile _file;
    private readonly object _gate = new();
    private Exception? _saveFailure;

    internal WindowsTelegramSession(string profile, TelegramSessionOwner owner,
        Func<TelegramSessionOwner, bool> isCurrent)
    {
        _owner = owner;
        _isCurrent = isCurrent;
        _file = new WindowsProtectedTelegramFile(profile, "telegram-sessions", ".session", CreateHeader(owner));
    }

    internal byte[]? Load()
    {
        lock (_gate)
        {
            RequireCurrentOwner();
            return _file.Read();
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
                _file.Write(session, replace: true, RequireCurrentOwner);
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
