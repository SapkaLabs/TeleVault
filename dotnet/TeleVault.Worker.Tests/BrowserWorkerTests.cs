using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class BrowserWorkerTests
{
    [TestMethod]
    public async Task LoopbackBootstrapAndTelegramSetupUseTheExistingWireContract()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The browser worker fixture uses the Windows archive profile.");

        var scratch = Directory.CreateTempSubdirectory("TeleVault-browser-worker-");
        try
        {
            string assets = Directory.CreateDirectory(Path.Combine(scratch.FullName, "reader")).FullName;
            var profile = new WindowsArchiveProfile(Path.Combine(scratch.FullName, "profile"));
            await using var host = new ArchiveWorkerHost(services =>
            {
                profile.RegisterArchive(services);
                profile.RegisterBrowser(services, assets);
            });
            await host.StartAsync();
            Uri launch = (await host.MintBrowserLaunchAsync())!;
            Assert.IsTrue(launch.Host.StartsWith("tv-", StringComparison.Ordinal));
            Assert.IsTrue(launch.Host.EndsWith(".localhost", StringComparison.Ordinal));

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(5),
            };
            using var noGrant = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, "/api/v1/telegram/setup");
            Assert.AreEqual(HttpStatusCode.Unauthorized, noGrant.StatusCode);
            using var noOrigin = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, "/api/v1/access/bootstrap",
                body: new { bootstrap = launch.Fragment[1..] }, origin: false);
            Assert.AreEqual(HttpStatusCode.Forbidden, noOrigin.StatusCode);
            using var bootstrap = await SendAsync(http, launch, IPAddress.IPv6Loopback, HttpMethod.Post, "/api/v1/access/bootstrap",
                body: new { bootstrap = launch.Fragment[1..] });
            Assert.AreEqual(HttpStatusCode.OK, bootstrap.StatusCode);
            Assert.IsTrue(bootstrap.Headers.CacheControl?.NoStore);
            Assert.IsFalse(bootstrap.Headers.Contains("Set-Cookie"));
            using var grant = JsonDocument.Parse(await bootstrap.Content.ReadAsStringAsync());
            string bearer = grant.RootElement.GetProperty("bearer").GetString()!;

            using var register = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Put, "/api/v1/telegram/setup", bearer,
                new { api_id = 123, api_hash = "0123456789abcdef0123456789abcdef" });
            Assert.AreEqual(HttpStatusCode.NoContent, register.StatusCode);
            using var created = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, "/api/v1/telegram/accounts", bearer,
                new { name = "Synthetic browser account" });
            Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
            using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            Assert.AreEqual("disconnected", createdBody.RootElement.GetProperty("phase").GetProperty("kind").GetString());
            Assert.AreEqual(JsonValueKind.Null, createdBody.RootElement.GetProperty("attempt").ValueKind);
            Assert.IsFalse(createdBody.RootElement.TryGetProperty("capture", out _));

            using var setup = await SendAsync(http, launch, IPAddress.IPv6Loopback, HttpMethod.Get, "/api/v1/telegram/setup", bearer);
            Assert.AreEqual(HttpStatusCode.OK, setup.StatusCode);
            string setupJson = await setup.Content.ReadAsStringAsync();
            Assert.IsFalse(setupJson.Contains("0123456789abcdef", StringComparison.Ordinal));
            using var view = JsonDocument.Parse(setupJson);
            Assert.IsTrue(view.RootElement.GetProperty("registered").GetBoolean());
            Assert.IsFalse(view.RootElement.GetProperty("registration_unavailable").GetBoolean());
            Assert.AreEqual(1, view.RootElement.GetProperty("accounts").GetArrayLength());

            using var revoke = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Delete, "/api/v1/access", bearer);
            Assert.AreEqual(HttpStatusCode.NoContent, revoke.StatusCode);
            using var afterRevoke = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, "/api/v1/telegram/setup", bearer);
            Assert.AreEqual(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);
            await host.StopAsync();
            Assert.IsNull(await host.MintBrowserLaunchAsync());
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, Uri launch, IPAddress address, HttpMethod method,
        string path, string? bearer = null, object? body = null, bool origin = true)
    {
        var target = new UriBuilder("http", address.ToString(), launch.Port, path).Uri;
        using var request = new HttpRequestMessage(method, target);
        request.Headers.Host = launch.Authority;
        if (origin && method != HttpMethod.Get)
            request.Headers.Add("Origin", launch.GetLeftPart(UriPartial.Authority));
        if (bearer is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await http.SendAsync(request);
    }
}
