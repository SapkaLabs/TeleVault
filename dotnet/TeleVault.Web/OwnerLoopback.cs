using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace TeleVault.Worker.Browser;

/// <summary>Reserves both loopback families on one port before handing the sockets to Kestrel.</summary>
internal sealed class OwnerLoopback : IDisposable
{
    private readonly Socket _v4;
    private readonly Socket _v6;

    internal OwnerLoopback(StableViewerOrigin? stable = null)
    {
        HostName = stable?.HostName ?? $"tv-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}.localhost";
        Secure = stable is not null;
        for (int attempt = 0; ; attempt++)
        {
            var v4 = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            Socket? v6 = null;
            try
            {
                v4.ExclusiveAddressUse = true;
                v4.Bind(new IPEndPoint(IPAddress.Loopback, stable?.Port ?? 0));
                var endpoint = (IPEndPoint)v4.LocalEndPoint!;
                v6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp)
                {
                    DualMode = false,
                    ExclusiveAddressUse = true,
                };
                v6.Bind(new IPEndPoint(IPAddress.IPv6Loopback, endpoint.Port));
                _v4 = v4;
                _v6 = v6;
                Port = endpoint.Port;
                return;
            }
            catch (SocketException error) when (stable is null && error.SocketErrorCode == SocketError.AddressAlreadyInUse && attempt < 4)
            {
                v6?.Dispose();
                v4.Dispose();
            }
            catch (SocketException error) when (stable is not null &&
                error.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                v6?.Dispose();
                v4.Dispose();
                throw new IOException("The saved Viewer port is unavailable. Free the port and retry.", error);
            }
            catch
            {
                v6?.Dispose();
                v4.Dispose();
                throw;
            }
        }
    }

    internal string HostName { get; }
    internal int Port { get; }
    internal bool Secure { get; }
    internal string Host => $"{HostName}:{Port}";
    internal string Origin => $"{(Secure ? "https" : "http")}://{Host}";

    internal Socket SocketFor(EndPoint endpoint)
    {
        if (endpoint.Equals(_v4.LocalEndPoint))
            return _v4;
        if (endpoint.Equals(_v6.LocalEndPoint))
            return _v6;
        throw new InvalidOperationException("The reader must use the reserved loopback sockets.");
    }

    public void Dispose()
    {
        _v6.Dispose();
        _v4.Dispose();
    }
}
