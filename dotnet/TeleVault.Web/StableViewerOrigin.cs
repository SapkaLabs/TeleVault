using System.Security.Cryptography.X509Certificates;

namespace TeleVault.Worker.Browser;

internal sealed record StableViewerOrigin(string HostName, ushort Port, X509Certificate2 Certificate) : IDisposable
{
    public void Dispose() => Certificate.Dispose();
}
