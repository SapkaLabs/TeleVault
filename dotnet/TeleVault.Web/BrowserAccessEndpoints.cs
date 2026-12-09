using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace TeleVault.Worker.Browser;

internal static class BrowserAccessEndpoints
{
    internal const int BodyLimit = 16 * 1024;
    internal const string McpPath = "/mcp";
    private const string Policy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; media-src 'self'; " +
        "img-src 'self' blob:; worker-src 'self'; manifest-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    internal static void MapBrowserAccess(this WebApplication app, OwnerBrowserAccess access, LocalAdministrator administrator, OwnerLoopback loopback, string assets)
    {
        var budget = new RequestBudget();
        app.Use(async (context, next) =>
        {
            var response = context.Response;
            response.Headers.CacheControl = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers.XContentTypeOptions = "nosniff";
            response.Headers.ContentSecurityPolicy = Policy;
            response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";

            var request = context.Request;
            var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            bool readOnly = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
            bool checkOrigin = request.Path == McpPath ? request.Headers.ContainsKey("Origin") : !readOnly;
            if ((loopback.Secure && !request.IsHttps) || !ExactHeader(request, "Host", loopback.Host) || target is null || !target.StartsWith('/') ||
                target.StartsWith("//", StringComparison.Ordinal) || EndpointIsRemote(context) ||
                checkOrigin && !ExactHeader(request, "Origin", loopback.Origin))
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (loopback.Secure)
                response.Headers.StrictTransportSecurity = "max-age=31536000";
            if (!budget.Admit())
            {
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                response.Headers.RetryAfter = "1";
                return;
            }

            try { await next(context); }
            catch (Exception error) when (!response.HasStarted)
            {
                response.StatusCode = error switch
                {
                    BrowserAccessExpiredException => StatusCodes.Status401Unauthorized,
                    BrowserAccessCapacityException => StatusCodes.Status429TooManyRequests,
                    Microsoft.AspNetCore.Http.BadHttpRequestException badRequest => badRequest.StatusCode,
                    JsonException or ArgumentException => StatusCodes.Status400BadRequest,
                    KeyNotFoundException => StatusCodes.Status404NotFound,
                    Telegram.TelegramAccountConflictException or Storage.ReaderPreferenceConflictException or Storage.LocalReaderConflictException
                        or Storage.ArchiveConnectionConflictException or Storage.ArchiveTopicConflictException =>
                        StatusCodes.Status409Conflict,
                    TimeoutException => StatusCodes.Status408RequestTimeout,
                    _ => StatusCodes.Status503ServiceUnavailable,
                };
                // The request body may still be unread when the endpoint rejects it.
                if (error is Storage.ArchiveQueryBusyException)
                    response.Headers.RetryAfter = "1";
                if (response.StatusCode == StatusCodes.Status413PayloadTooLarge)
                    response.Headers.Connection = "close";
            }
        });

        app.MapBrowserShell(assets, loopback.Secure);

        app.MapGet("/api/v1/access/status", () => new { configured = administrator.Configured });
        app.MapPost("/api/v1/access/setup", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var input = await ReadBodyAsync<SetupRequest>(request, cancellation, BodyLimit);
            return TypedResults.Ok(new { codes = administrator.Configure(input.SetupToken, input.Password) });
        });
        app.MapPost("/api/v1/access/login", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var input = await ReadBodyAsync<LoginRequest>(request, cancellation, BodyLimit);
            return TypedResults.Ok(new BrowserGrantResponse(administrator.SignIn(input.Password)));
        });
        app.MapPost("/api/v1/access/recover", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var input = await ReadBodyAsync<RecoveryRequest>(request, cancellation, BodyLimit);
            return TypedResults.Ok(new { codes = administrator.Recover(input.Code, input.Password) });
        });
        app.MapPost("/api/v1/access/recovery-codes", (HttpRequest request) =>
            TypedResults.Ok(new { codes = administrator.RotateCodes(Bearer(request)) }));

        app.MapDelete("/api/v1/access", (HttpRequest request, CancellationToken _) =>
        {
            access.Revoke(Bearer(request));
            return TypedResults.NoContent();
        }).WithName("RevokeBrowserAccess").WithSummary("Revoke the current tab grant");
    }

    internal static string Bearer(HttpRequest request) => request.Headers.Authorization is { Count: 1 } values &&
        values[0] is { } value && value.StartsWith("Bearer ", StringComparison.Ordinal) ? value[7..] : throw new BrowserAccessExpiredException();

    internal static async Task<T> ReadBodyAsync<T>(HttpRequest request, CancellationToken cancellation, int maximumBytes = 1024) where T : class
    {
        var limit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false })
            limit.MaxRequestBodySize = maximumBytes;
        if (request.ContentLength > maximumBytes)
            throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
        if (!request.HasJsonContentType())
            throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Expected a JSON request.", StatusCodes.Status400BadRequest);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return await request.ReadFromJsonAsync<T>(deadline.Token) ?? throw new JsonException("Expected a JSON body.");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("The reader request timed out.");
        }
    }

    internal static void MapBrowserShell(this WebApplication app, string assets, bool installable)
    {
        const string versionPlaceholder = "__TELEVAULT_VIEWER_VERSION__";
        const string manifestLink = """<link rel="manifest" href="/manifest.webmanifest">""";
        var revision = new Lazy<string>(() =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (string name in new[] { "index.html", "app.js", "app.css", "media-worker.js" })
            {
                using var file = File.OpenRead(Path.Combine(assets, name));
                hash.AppendData(SHA256.HashData(file));
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        });
        var shell = new Lazy<string>(() =>
        {
            string html = File.ReadAllText(Path.Combine(assets, "index.html"));
            if (html.Contains(versionPlaceholder, StringComparison.Ordinal))
                html = html.Replace(versionPlaceholder, revision.Value, StringComparison.Ordinal);
            return installable ? html : html.Replace(manifestLink, "", StringComparison.Ordinal);
        });

        foreach (var path in new[]
        {
            "/", "/configuration/telegram-accounts", "/configuration/capture-policy", "/configuration/local-readers", "/configuration/archive-connections",
            "/configuration/storage", "/profile",
            "/message-links/{handle:length(32):guid}",
            "/{account:long:min(1)}", "/{account:long:min(1)}/{chat:long:min(1)}",
            "/{account:long:min(1)}/{chat:long:min(1)}/messages/{message:long:min(1)}",
            "/{account:long:min(1)}/{chat:long:min(1)}/topics/{topic:long:min(1)}",
        })
        {
            app.MapGet(path, (CancellationToken _) => TypedResults.Text(shell.Value, "text/html; charset=utf-8"))
                .WithSummary("Get the local TeleVault browser shell");
        }
        app.MapGet("/app.js", (CancellationToken _) => Asset(assets, "app.js", "text/javascript; charset=utf-8"));
        app.MapGet("/app.css", (CancellationToken _) => Asset(assets, "app.css", "text/css; charset=utf-8"));
        app.MapGet("/signin-archive-cutout.png", (CancellationToken _) => Asset(assets, "signin-archive-cutout.png", "image/png"));
        app.MapGet("/media-worker.js", (CancellationToken _) => Asset(assets, "media-worker.js", "text/javascript; charset=utf-8"));
        if (installable)
            app.MapGet("/manifest.webmanifest", (CancellationToken _) => Asset(assets, "manifest.webmanifest", "application/manifest+json"));
        app.MapGet("/viewer-192.png", (CancellationToken _) => Asset(assets, "viewer-192.png", "image/png"));
        app.MapGet("/viewer-512.png", (CancellationToken _) => Asset(assets, "viewer-512.png", "image/png"));
        app.MapGet("/viewer-version", () => TypedResults.Text(revision.Value, "text/plain"))
            .WithSummary("Read the public revision of the installed Viewer shell");
    }

    private static bool ExactHeader(HttpRequest request, string header, string expected) =>
        request.Headers[header] is { Count: 1 } values && string.Equals(values[0], expected, StringComparison.Ordinal);

    private static bool EndpointIsRemote(HttpContext context) =>
        context.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer);

    private static PhysicalFileHttpResult Asset(string root, string name, string type) => TypedResults.PhysicalFile(Path.Combine(root, name), type);

    private sealed record SetupRequest(string SetupToken, string Password);
    private sealed record LoginRequest(string Password);
    private sealed record RecoveryRequest(string Code, string Password);

    /// <summary>The in-memory grant returned to an authenticated tab.</summary>
    private sealed record BrowserGrantResponse(string Bearer);

    private sealed class RequestBudget
    {
        private static readonly long Interval = System.Diagnostics.Stopwatch.Frequency / 250;
        private readonly Lock _gate = new();
        private long _next;

        internal bool Admit()
        {
            lock (_gate)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                long slot = Math.Max(now, _next);
                if (slot - now >= Interval * 256)
                    return false;
                _next = slot + Interval;
                return true;
            }
        }
    }
}
