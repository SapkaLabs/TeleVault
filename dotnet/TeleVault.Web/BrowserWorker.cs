using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TeleVault.Contracts;

namespace TeleVault.Worker.Browser;

internal sealed class BrowserWorker(string assets, Action<WebApplication, OwnerBrowserAccess> mapArchiveEndpoints,
    Func<long, long, WorkspaceAccess?> resolveMembership, Func<OwnerBrowserAccess, LocalAdministrator> createAdministrator,
    Func<X509Certificate2?> openCertificate, string hostName, int port) : IHostedService
{
    private Run? _running;

    internal Uri? MintLaunch() => Volatile.Read(ref _running) is { } active
        ? new Uri(active.Loopback.Origin + active.Administrator.LaunchPath) : null;

    internal Uri? ViewerOrigin => Volatile.Read(ref _running) is { } active ? new Uri(active.Loopback.Origin) : null;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var certificate = openCertificate();
        OwnerLoopback? reserved = null;
        var access = new OwnerBrowserAccess(workspace: 1, TimeProvider.System, resolveMembership);
        WebApplication? app = null;
        try
        {
            var loopback = reserved = new OwnerLoopback(hostName, port, certificate is not null);
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                Args = [],
                ContentRootPath = assets,
                EnvironmentName = Environments.Production,
            });
            builder.Logging.ClearProviders();
            builder.WebHost.UseSockets(options => options.CreateBoundListenSocket = loopback.SocketFor);
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = BrowserAccessEndpoints.BodyLimit;
                options.Limits.MaxConcurrentConnections = 64;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
                options.Listen(IPAddress.Loopback, loopback.Port, ConfigureEndpoint);
                options.Listen(IPAddress.IPv6Loopback, loopback.Port, ConfigureEndpoint);
            });
            void ConfigureEndpoint(ListenOptions endpoint)
            {
                endpoint.Protocols = HttpProtocols.Http1;
                if (certificate is not null)
                    endpoint.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificate = certificate });
            }
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                var serialization = options.SerializerOptions;
                serialization.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                serialization.PropertyNameCaseInsensitive = false;
                serialization.AllowDuplicateProperties = false;
                serialization.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
                serialization.RespectRequiredConstructorParameters = true;
                serialization.RespectNullableAnnotations = true;
                serialization.NumberHandling = JsonNumberHandling.Strict;
                serialization.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
            });

            app = builder.Build();
            var administrator = createAdministrator(access);
            app.MapBrowserAccess(access, administrator, loopback, assets);
            mapArchiveEndpoints(app, access);
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _running, new Run(app, loopback, access, administrator, certificate));
        }
        catch
        {
            access.Close();
            try
            {
                if (app is not null)
                    await app.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                reserved?.Dispose();
                certificate?.Dispose();
            }
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, null) is not { } active)
            return;

        active.Access.Close();
        try { await active.App.StopAsync(cancellationToken).ConfigureAwait(false); }
        finally
        {
            try { await active.App.DisposeAsync().ConfigureAwait(false); }
            finally
            {
                active.Loopback.Dispose();
                active.Certificate?.Dispose();
            }
        }
    }

    private sealed record Run(WebApplication App, OwnerLoopback Loopback, OwnerBrowserAccess Access, LocalAdministrator Administrator,
        X509Certificate2? Certificate);
}
