using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace TeleVault.Platform.Windows;

[SupportedOSPlatform("windows")]
public static class WindowsViewerCertificateTrust
{
    public static void TrustCurrentUser(X509Certificate2 certificate)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
        if (Contains(store, certificate))
            return;
        certificate.FriendlyName = "TeleVault Viewer";
        store.Add(certificate);
        if (!Contains(store, certificate))
            throw new InvalidOperationException("Windows did not add the TeleVault Viewer certificate to your trusted certificates.");
    }

    private static bool Contains(X509Store store, X509Certificate2 certificate)
    {
        var certificates = store.Certificates;
        try { return certificates.Contains(certificate); }
        finally
        {
            foreach (var entry in certificates)
                entry.Dispose();
        }
    }
}
