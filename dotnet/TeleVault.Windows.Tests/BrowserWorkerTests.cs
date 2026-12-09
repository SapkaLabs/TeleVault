using TeleVault.Platform.Windows;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed partial class BrowserWorkerTests
{
    private const string BrowserFixtureHost = "synthetic-viewer.localhost";

    [TestMethod]
    public async Task LoopbackBootstrapAndTelegramSetupUseTheExistingWireContract()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The browser worker fixture uses the Windows archive profile.");

        var scratch = Directory.CreateTempSubdirectory("TeleVault-browser-worker-");
        try
        {
            string assets = Directory.CreateDirectory(Path.Combine(scratch.FullName, "reader")).FullName;
            var profile = CreateBrowserProfile(scratch.FullName);
            await using var host = new ArchiveWorkerHost(services =>
            {
                profile.RegisterArchive(services);
                profile.RegisterBrowser(services, assets);
            });
            await host.StartAsync();
            Uri launch = (await host.MintBrowserLaunchAsync())!;
            Assert.AreEqual(BrowserFixtureHost, launch.Host);
            Assert.AreEqual(DataDirectory.Open(Path.Combine(scratch.FullName, "profile")).ReadViewerAddress().Port, launch.Port);
            Assert.IsTrue(launch.Fragment.StartsWith("#setup=", StringComparison.Ordinal));
            Assert.AreEqual(string.Empty, launch.Query);

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(5),
            };
            using var noGrant = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, "/api/v1/telegram/setup");
            Assert.AreEqual(HttpStatusCode.Unauthorized, noGrant.StatusCode);
            var otherHost = new UriBuilder(launch) { Host = "another.localhost" }.Uri;
            using var wrongHost = await SendAsync(http, otherHost, IPAddress.Loopback, HttpMethod.Get, "/api/v1/access/status");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongHost.StatusCode);
            using var noOrigin = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, "/api/v1/access/login",
                body: new { password = "synthetic-test-password" }, origin: false);
            Assert.AreEqual(HttpStatusCode.Forbidden, noOrigin.StatusCode);
            using var bootstrap = await SignInAsync(http, launch, IPAddress.IPv6Loopback);
            Assert.AreEqual(HttpStatusCode.OK, bootstrap.StatusCode);
            Assert.IsTrue(bootstrap.Headers.CacheControl?.NoStore);
            Assert.IsFalse(bootstrap.Headers.Contains("Set-Cookie"));
            using var grant = JsonDocument.Parse(await bootstrap.Content.ReadAsStringAsync());
            string bearer = grant.RootElement.GetProperty("bearer").GetString()!;
            using var mcp = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get,
                "/api/v1/access/archive-connections", bearer);
            mcp.EnsureSuccessStatusCode();
            using var mcpSettings = JsonDocument.Parse(await mcp.Content.ReadAsStringAsync());
            Assert.AreEqual(new Uri(launch, "/mcp").AbsoluteUri, mcpSettings.RootElement.GetProperty("endpoint").GetString());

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
            await host.StartAsync();
            var reopened = (await host.MintBrowserLaunchAsync())!;
            Assert.AreEqual(launch.GetLeftPart(UriPartial.Authority), reopened.GetLeftPart(UriPartial.Authority));
            using var accessStatus = await SendAsync(http, reopened, IPAddress.Loopback, HttpMethod.Get, "/api/v1/access/status");
            using var status = JsonDocument.Parse(await accessStatus.Content.ReadAsStringAsync());
            Assert.IsTrue(status.RootElement.GetProperty("configured").GetBoolean());

            var data = DataDirectory.Open(Path.Combine(scratch.FullName, "profile"));
            const string updatedHost = "renamed-viewer.localhost";
            ViewerAddress updated;
            using (var reservation = new OwnerLoopback(updatedHost, 0))
                updated = data.SaveViewerAddress(updatedHost, reservation.Port);
            Assert.AreEqual(reopened.GetLeftPart(UriPartial.Authority),
                (await host.MintBrowserLaunchAsync())!.GetLeftPart(UriPartial.Authority));
            await host.StopAsync();
            await host.StartAsync();
            var configured = (await host.MintBrowserLaunchAsync())!;
            Assert.AreEqual(updated.Host, configured.Host);
            Assert.AreEqual(updated.Port, configured.Port);
            using var configuredStatus = await SendAsync(http, configured, IPAddress.IPv6Loopback, HttpMethod.Get, "/api/v1/access/status");
            Assert.AreEqual(HttpStatusCode.OK, configuredStatus.StatusCode);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task AuthorizedBrowserCommandsContinueTheSameCodeAndPasswordAttempt()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The browser worker fixture uses the Windows archive profile.");

        var root = Directory.CreateTempSubdirectory("TeleVault-browser-login-");
        try
        {
            var profile = CreateBrowserProfile(root.FullName);
            var diagnosticSink = new DiscoveryDiagnosticSink();
            await using var host = new ArchiveWorkerHost(services =>
            {
                profile.RegisterArchive(services);
                services.AddSingleton(provider => new TelegramAccounts(
                    provider.GetRequiredService<LocalArchive.MountedArchive>().Metadata,
                    (_, _) => new SyntheticLogin(), diagnostics: new WorkerDiagnostics(Guid.NewGuid(), diagnosticSink)));
                profile.RegisterBrowser(services, root.FullName);
            });
            await host.StartAsync();
            Uri launch = (await host.MintBrowserLaunchAsync())!;
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(5),
            };
            using var bootstrap = await SignInAsync(http, launch, IPAddress.Loopback);
            using var bootstrapBody = JsonDocument.Parse(await bootstrap.Content.ReadAsStringAsync());
            string bearer = bootstrapBody.RootElement.GetProperty("bearer").GetString()!;
            using var register = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Put, "/api/v1/telegram/setup", bearer,
                new { api_id = 456, api_hash = "0123456789abcdef0123456789abcdef" });
            Assert.AreEqual(HttpStatusCode.NoContent, register.StatusCode);
            using var created = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, "/api/v1/telegram/accounts", bearer,
                new { name = "Synthetic challenged account" });
            Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);

            const string attempts = "/api/v1/telegram/accounts/1/login-attempts";
            using var begin = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, attempts, bearer, new { phone = "+15550100001" });
            Assert.AreEqual(HttpStatusCode.Accepted, begin.StatusCode);
            using var beginBody = JsonDocument.Parse(await begin.Content.ReadAsStringAsync());
            string attempt = beginBody.RootElement.GetProperty("attempt").GetString()!;
            var code = await WaitForPhaseAsync(http, launch, bearer, "code");
            Assert.AreEqual(attempt, code.GetProperty("attempt").GetString());
            Assert.AreEqual(1700000000L, code.GetProperty("phase").GetProperty("prompt").GetProperty("resend_at").GetInt64());
            Assert.AreEqual("telegram", code.GetProperty("phase").GetProperty("prompt").GetProperty("delivery").GetString());

            using var stale = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, $"{attempts}/{Guid.NewGuid():N}", bearer,
                new { kind = "code", code = "12345" });
            Assert.AreEqual(HttpStatusCode.NotFound, stale.StatusCode);
            using var submitCode = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, $"{attempts}/{attempt}", bearer,
                new { kind = "code", code = "12345" });
            Assert.AreEqual(HttpStatusCode.Accepted, submitCode.StatusCode);
            var password = await WaitForPhaseAsync(http, launch, bearer, "password");
            Assert.AreEqual(attempt, password.GetProperty("attempt").GetString());
            using var submitPassword = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post, $"{attempts}/{attempt}", bearer,
                new { kind = "password", password = "synthetic password" });
            Assert.AreEqual(HttpStatusCode.Accepted, submitPassword.StatusCode);
            var connected = await WaitForPhaseAsync(http, launch, bearer, "connected");
            Assert.IsFalse(connected.GetProperty("phase").GetProperty("paused").GetBoolean());
            Assert.IsFalse(connected.TryGetProperty("telegram_user", out _));

            using var discovery = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Post,
                "/api/v1/telegram/accounts/1/discovery", bearer, new { restart = true });
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, discovery.StatusCode);
            using var discoveryBody = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync());
            Assert.AreEqual("rate_limited", discoveryBody.RootElement.GetProperty("problem").GetString());
            Assert.AreEqual(19, discoveryBody.RootElement.GetProperty("retry_after_seconds").GetInt32());
            var events = diagnosticSink.Entries.ToArray();
            var started = events.Single(entry => entry.Event == DiagnosticEvent.TelegramDiscoveryStarted);
            var failed = events.Single(entry => entry.Event == DiagnosticEvent.TelegramDiscoveryFailed);
            Assert.AreEqual(started.Operation, failed.Operation);
            Assert.AreEqual(TelegramDiscoveryProblem.RateLimited, failed.DiscoveryProblem);
            Assert.AreEqual(420, failed.RpcCode);
            Assert.AreEqual(19, failed.RetryAfterSeconds);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task EventStreamReplaysCommittedChangesAndClosesAfterGrantRevocation()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("The browser worker fixture uses the Windows archive profile.");

        var scratch = Directory.CreateTempSubdirectory("TeleVault-browser-replay-");
        try
        {
            IArchiveMetadata? metadata = null;
            var profile = CreateBrowserProfile(scratch.FullName);
            await using var host = new ArchiveWorkerHost(services =>
            {
                profile.RegisterArchive(services);
                profile.RegisterBrowser(services, scratch.FullName);
                services.AddHostedService(provider => new ReplayRecorder(() =>
                    metadata = provider.GetRequiredService<LocalArchive.MountedArchive>().Metadata));
            });
            await host.StartAsync();
            Uri launch = (await host.MintBrowserLaunchAsync())!;
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(5),
            };
            using var bootstrap = await SignInAsync(http, launch, IPAddress.Loopback);
            using var grant = JsonDocument.Parse(await bootstrap.Content.ReadAsStringAsync());
            string bearer = grant.RootElement.GetProperty("bearer").GetString()!;
            using var work = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, "/api/v1/work/snapshot", bearer);
            Assert.AreEqual(HttpStatusCode.OK, work.StatusCode);
            using var view = JsonDocument.Parse(await work.Content.ReadAsStringAsync());
            Assert.AreEqual(0, view.RootElement.GetProperty("jobs").GetArrayLength());
            var mark = view.RootElement.GetProperty("cursor");
            var cursor = new ArchiveCursor(mark.GetProperty("archive").GetString()!, mark.GetProperty("epoch").GetString()!,
                mark.GetProperty("workspace").GetInt64(), mark.GetProperty("sequence").GetInt64());
            metadata!.CreateTelegramAccount(1, "Synthetic replay account");
            string query = FormattableString.Invariant($"archive={cursor.Archive}&epoch={cursor.Epoch}&workspace={cursor.Workspace}&sequence={cursor.Sequence}");
            var eventsUrl = new UriBuilder("http", IPAddress.Loopback.ToString(), launch.Port, "/api/v1/events") { Query = query }.Uri;
            using var request = new HttpRequestMessage(HttpMethod.Get, eventsUrl);
            request.Headers.Host = launch.Authority;
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Assert.AreEqual(": connected", await reader.ReadLineAsync(timeout.Token));
            Assert.AreEqual(string.Empty, await reader.ReadLineAsync(timeout.Token));
            Assert.AreEqual("event: archive", await reader.ReadLineAsync(timeout.Token));
            Assert.AreEqual(FormattableString.Invariant($"id: {cursor.Sequence + 1}"), await reader.ReadLineAsync(timeout.Token));
            string data = (await reader.ReadLineAsync(timeout.Token))!;
            using var item = JsonDocument.Parse(data[6..]);
            Assert.AreEqual(1, item.RootElement.GetProperty("version").GetInt32());
            Assert.AreEqual(1L, item.RootElement.GetProperty("account").GetInt64());
            Assert.AreEqual("account", item.RootElement.GetProperty("resource").GetString());
            Assert.IsFalse(data.Contains("Synthetic replay account", StringComparison.Ordinal));
            Assert.AreEqual(string.Empty, await reader.ReadLineAsync(timeout.Token));

            using var revoke = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Delete, "/api/v1/access", bearer);
            Assert.AreEqual(HttpStatusCode.NoContent, revoke.StatusCode);
            Assert.IsNull(await reader.ReadLineAsync(timeout.Token));
            using var revokedView = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, "/api/v1/work/snapshot", bearer);
            Assert.AreEqual(HttpStatusCode.Unauthorized, revokedView.StatusCode);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private sealed class ReplayRecorder(Action opened) : Microsoft.Extensions.Hosting.IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            opened();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task<JsonElement> WaitForPhaseAsync(HttpClient http, Uri launch, string bearer, string kind)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            using var response = await SendAsync(http, launch, IPAddress.Loopback, HttpMethod.Get, "/api/v1/telegram/setup", bearer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var account = body.RootElement.GetProperty("accounts")[0];
            if (account.GetProperty("phase").GetProperty("kind").GetString() == kind)
                return account.Clone();
            await Task.Delay(15);
        }
        throw new AssertFailedException($"Timed out waiting for Telegram phase {kind}.");
    }

    private sealed class DiscoveryDiagnosticSink : IWorkerDiagnostics
    {
        internal System.Collections.Concurrent.ConcurrentQueue<DiagnosticEntry> Entries { get; } = new();
        public void Write(Guid run, DiagnosticEntry entry) => Entries.Enqueue(entry);
    }

    private sealed class SyntheticLogin : ITelegramAccountClient
    {
        public Task<TelegramLoginReply> SendCodeAsync(string phone) => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Code(
            new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms, DateTimeOffset.FromUnixTimeSeconds(1700000000))));

        public Task<TelegramLoginReply> ResendCodeAsync() => throw new AssertFailedException("Resend was not requested");
        public Task<TelegramLoginReply> SubmitCodeAsync(string code) => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Password());
        public Task<TelegramLoginReply> SubmitPasswordAsync(string password) => Task.FromResult<TelegramLoginReply>(new TelegramLoginReply.Authorized(717));
        public Task<TelegramLoginReply> VerifyAsync() => throw new AssertFailedException("Verification was not requested");
        public Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin) => throw new AssertFailedException("Revocation was not requested");
        public Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish) =>
            throw new TelegramDiscoveryUnavailableException(TelegramDiscoveryProblem.RateLimited, rpcCode: 420, retryAfterSeconds: 19);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static LocalArchive CreateBrowserProfile(string root)
    {
        var data = DataDirectory.Open(Path.Combine(root, "profile"));
        using var reservation = new OwnerLoopback(BrowserFixtureHost, 0);
        data.SaveViewerAddress(BrowserFixtureHost, reservation.Port);
        return new LocalArchive(data, new DpapiSecretProtector(), new WindowsArchiveFiles(), new WindowsArchiveWriterLease());
    }

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient http, Uri launch, IPAddress address)
    {
        const string password = "synthetic-test-password";
        using var setup = await SendAsync(http, launch, address, HttpMethod.Post, "/api/v1/access/setup",
            body: new { setup_token = launch.Fragment["#setup=".Length..], password });
        Assert.AreEqual(HttpStatusCode.OK, setup.StatusCode);
        return await SendAsync(http, launch, address, HttpMethod.Post, "/api/v1/access/login", body: new { password });
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, Uri launch, IPAddress address, HttpMethod method,
        string path, string? bearer = null, object? body = null, bool origin = true, string? range = null, string? ifRange = null)
    {
        var target = new Uri(new UriBuilder("http", address.ToString(), launch.Port).Uri, path);
        using var request = new HttpRequestMessage(method, target);
        request.Headers.Host = launch.Authority;
        if (origin && method != HttpMethod.Get)
            request.Headers.Add("Origin", launch.GetLeftPart(UriPartial.Authority));
        if (bearer is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null)
            request.Content = body as HttpContent ?? JsonContent.Create(body);
        if (range is not null)
            request.Headers.TryAddWithoutValidation("Range", range);
        if (ifRange is not null)
            request.Headers.TryAddWithoutValidation("If-Range", ifRange);
        return await http.SendAsync(request);
    }
}
