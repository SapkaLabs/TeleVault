using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class DpapiSecretProtector : ISecretProtector
{
    public byte[] Protect(byte[] payload, byte[] binding) =>
        ProtectedData.Protect(payload, binding, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] payload, byte[] binding) =>
        ProtectedData.Unprotect(payload, binding, DataProtectionScope.CurrentUser);
}
