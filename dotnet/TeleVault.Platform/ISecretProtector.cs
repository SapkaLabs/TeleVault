namespace TeleVault.Platform;

/// <summary>Protects bytes for the current local identity and a caller-supplied purpose binding.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] payload, byte[] binding);
    byte[] Unprotect(byte[] payload, byte[] binding);
}
