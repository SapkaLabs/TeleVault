using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using TeleVault.Platform;
using TeleVault.Worker.Browser;

namespace TeleVault.Worker.Storage;

internal sealed class ViewerOriginStore(string directory, ArchiveIdentity identity, ISecretProtector protector,
    IArchiveFiles files, TimeProvider clock)
{
    private const int HeaderSize = 4 + sizeof(ushort);
    private const int MaxSize = 16 * 1024;
    private readonly byte[] _binding = SHA256.HashData(Encoding.ASCII.GetBytes($"TeleVault Viewer origin v1:{identity.Value}"));
    private readonly string _path = Path.Combine(directory, "viewer-origin.protected");
    private string HostName => $"tv-{Convert.ToHexStringLower(_binding.AsSpan(0, 16))}.localhost";

    internal StableViewerOrigin? Read()
    {
        var origin = ReadStored();
        if (origin is null || origin.Certificate.NotAfter.ToUniversalTime() > clock.GetUtcNow().UtcDateTime)
            return origin;
        origin.Dispose();
        return null;
    }

    internal void Enroll(Action<X509Certificate2> trust)
    {
        using var current = ReadStored();
        var now = clock.GetUtcNow();
        if (current is not null && current.Certificate.NotAfter.ToUniversalTime() > now.AddDays(30).UtcDateTime)
        {
            TrustPublicCertificate(current.Certificate, trust);
            return;
        }

        // Hold both new sockets until the selected port is saved. Renewal uses the existing port.
        using var reservation = current is null ? new OwnerLoopback() : null;
        ushort port = current?.Port ?? checked((ushort)reservation!.Port);
        using var certificate = CreateCertificate(now);
        Publish(port, certificate, trust);
    }

    private StableViewerOrigin? ReadStored()
    {
        using var storage = files.PinFolder(directory, create: false);
        try
        {
            using var file = files.OpenFile(_path, FileAccess.Read, FileShare.Read, FileMode.Open);
            if (file.Length is <= 0 or > MaxSize)
                return null;
            var ciphertext = new byte[(int)file.Length];
            file.ReadExactly(ciphertext);
            byte[] payload = protector.Unprotect(ciphertext, _binding);
            try
            {
                if (payload.Length <= HeaderSize || !payload.AsSpan(0, 4).SequenceEqual("TVV1"u8))
                    return null;
                ushort port = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(4));
                if (port < 1024)
                    return null;
                // Windows TLS requires a CNG key container. The certificate owns the temporary import.
                var flags = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
                var certificate = X509CertificateLoader.LoadPkcs12(payload.AsSpan(HeaderSize), default(ReadOnlySpan<char>), flags);
                if (certificate.HasPrivateKey && certificate.MatchesHostname(HostName, allowWildcards: false, allowCommonName: false))
                    return new StableViewerOrigin(HostName, port, certificate);
                certificate.Dispose();
                return null;
            }
            finally { CryptographicOperations.ZeroMemory(payload); }
        }
        catch (Exception error) when (error is FileNotFoundException or CryptographicException)
        {
            // A restored directory can belong to another Windows profile. The owner can enroll it again.
            return null;
        }
    }

    private X509Certificate2 CreateCertificate(DateTimeOffset now)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={HostName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(HostName);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1));
    }

    private void Publish(ushort port, X509Certificate2 certificate, Action<X509Certificate2> trust)
    {
        byte[] keyPair = certificate.Export(X509ContentType.Pkcs12);
        var payload = new byte[HeaderSize + keyPair.Length];
        byte[] encrypted;
        try
        {
            "TVV1"u8.CopyTo(payload);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), port);
            keyPair.CopyTo(payload, HeaderSize);
            encrypted = protector.Protect(payload, _binding);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyPair);
            CryptographicOperations.ZeroMemory(payload);
        }

        using var storage = files.PinFolder(directory, create: false);
        string pending = Path.Combine(directory, $".viewer-origin-{Guid.NewGuid():N}.pending");
        var output = files.OpenFile(pending, FileAccess.Write, FileShare.None, FileMode.CreateNew);
        try
        {
            using (output)
            {
                output.Write(encrypted);
                output.Flush(flushToDisk: true);
            }
            TrustPublicCertificate(certificate, trust);
            if (!files.TryPublish(pending, _path, replace: true))
                throw new IOException("TeleVault could not save the browser installation address.");
        }
        finally { File.Delete(pending); }
    }

    private static void TrustPublicCertificate(X509Certificate2 certificate, Action<X509Certificate2> trust)
    {
        using var publicCertificate = X509CertificateLoader.LoadCertificate(certificate.RawData);
        trust(publicCertificate);
    }
}
