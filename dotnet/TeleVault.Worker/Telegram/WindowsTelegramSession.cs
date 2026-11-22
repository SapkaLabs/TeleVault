using TeleVault.Platform;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramSessionOwner(
    ArchiveIdentity Archive, AccountArchive Account, Guid RegistrationRevision, long Generation);

internal enum TelegramChallengeKind { Code, Password, Unsupported }

internal sealed record TelegramChallenge(TelegramChallengeKind Kind, string Phone, string Token, TelegramCodePrompt? Prompt = null)
{
    public override string ToString() => Kind.ToString();
}

/// <summary>Persists the client's actual session bytes under one Windows profile and account generation.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTelegramSession
{
    private const int HeaderLength = 4 + 32 + 16 + 3 * sizeof(long);
    private readonly TelegramSessionOwner _owner;
    private readonly ISecretProtector _protector;
    private readonly Func<TelegramSessionOwner, bool> _isCurrent;
    private readonly WindowsProtectedTelegramFile _file;
    private readonly WindowsProtectedTelegramFile _challenge;
    private readonly object _gate = new();
    private Exception? _saveFailure;

    internal WindowsTelegramSession(string profile, TelegramSessionOwner owner,
        Func<TelegramSessionOwner, bool> isCurrent, ISecretProtector protector)
    {
        _owner = owner;
        _isCurrent = isCurrent;
        _protector = protector;
        _file = new WindowsProtectedTelegramFile(profile, "telegram-sessions", ".session", CreateHeader(owner, "TVS1"u8), protector);
        _challenge = new WindowsProtectedTelegramFile(profile, "telegram-sessions", ".challenge", CreateHeader(owner, "TVC1"u8), protector);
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

    internal TelegramChallenge? LoadChallenge()
    {
        RequireCurrentOwner();
        if (_challenge.Read() is not { } bytes)
            return null;
        try
        {
            var challenge = JsonSerializer.Deserialize<TelegramChallenge>(bytes);
            if (challenge is null || string.IsNullOrEmpty(challenge.Phone) || string.IsNullOrEmpty(challenge.Token) ||
                !Enum.IsDefined(challenge.Kind) || (challenge.Kind == TelegramChallengeKind.Code) != (challenge.Prompt is not null))
                throw new InvalidDataException("The protected Telegram challenge is invalid.");
            return challenge;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The protected Telegram challenge is invalid.", error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal void SaveChallenge(TelegramChallenge challenge)
    {
        RequireCurrentOwner();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(challenge);
        try
        {
            _challenge.Write(bytes, replace: true, RequireCurrentOwner);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal void DeleteChallenge() => _challenge.Delete();

    internal ImmutableArray<byte> ProtectCaptureRecord(TelegramCaptureSecret purpose, byte[] value)
    {
        try
        {
            return ImmutableArray.Create(_protector.Protect(value, CaptureEntropy(purpose)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(value);
        }
    }

    internal byte[] ReadCaptureRecord(TelegramCaptureSecret purpose, ImmutableArray<byte> value) =>
        _protector.Unprotect(value.ToArray(), CaptureEntropy(purpose));

    private byte[] CaptureEntropy(TelegramCaptureSecret purpose)
    {
        var binding = new byte[4 + 32 + 2 * sizeof(long) + sizeof(byte)];
        "TVB1"u8.CopyTo(binding);
        Encoding.ASCII.GetBytes(_owner.Archive.Value, binding.AsSpan(4, 32));
        BinaryPrimitives.WriteInt64LittleEndian(binding.AsSpan(36), _owner.Account.WorkspaceId);
        BinaryPrimitives.WriteInt64LittleEndian(binding.AsSpan(44), _owner.Account.AccountId);
        binding[52] = (byte)purpose;
        return binding;
    }

    internal void DeleteRevokedSession()
    {
        DeleteIfAvailable(_file);
        DeleteIfAvailable(_challenge);
    }

    private static void DeleteIfAvailable(WindowsProtectedTelegramFile file)
    {
        try { file.Delete(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The old generation remains fenced if an encrypted file cannot be deleted.
        }
    }

    private void RequireCurrentOwner()
    {
        if (!_isCurrent(_owner))
            throw new IOException("The Telegram authorization generation is stale.");
    }

    private static byte[] CreateHeader(TelegramSessionOwner owner, ReadOnlySpan<byte> format)
    {
        var header = new byte[HeaderLength];
        format.CopyTo(header);
        Encoding.ASCII.GetBytes(owner.Archive.Value.AsSpan(), header.AsSpan(4, 32));
        owner.RegistrationRevision.TryWriteBytes(header.AsSpan(36, 16));
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(52), owner.Account.WorkspaceId);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(60), owner.Account.AccountId);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(68), owner.Generation);
        return header;
    }
}
