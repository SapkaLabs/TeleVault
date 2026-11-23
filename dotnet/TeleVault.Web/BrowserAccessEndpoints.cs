using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace TeleVault.Worker.Browser;

internal static class BrowserAccessEndpoints
{
    internal const int BodyLimit = 16 * 1024;
    private const string Policy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; media-src 'self'; " +
        "img-src 'self'; worker-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    internal static void MapBrowserAccess(this WebApplication app, OwnerBrowserAccess access, OwnerLoopback loopback, string assets)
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
            if (!ExactHeader(request, "Host", loopback.Host) || target is null || !target.StartsWith('/') ||
                target.StartsWith("//", StringComparison.Ordinal) || EndpointIsRemote(context) ||
                !readOnly && !ExactHeader(request, "Origin", loopback.Origin))
            {
                response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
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
                    Telegram.TelegramAccountConflictException or Storage.ReaderPreferenceConflictException => StatusCodes.Status409Conflict,
                    TimeoutException => StatusCodes.Status408RequestTimeout,
                    _ => StatusCodes.Status503ServiceUnavailable,
                };
                // The request body may still be unread when the endpoint rejects it.
                if (response.StatusCode == StatusCodes.Status413PayloadTooLarge)
                    response.Headers.Connection = "close";
            }
        });

        app.MapGet("/", (CancellationToken _) => Asset(assets, "index.html", "text/html; charset=utf-8"))
            .WithName("ReaderPage").WithSummary("Get the local reader shell");
        app.MapGet("/open/{navigation}", Results<PhysicalFileHttpResult, NotFound> (string navigation, CancellationToken _) =>
            navigation.Length == 32 && navigation.All(char.IsAsciiHexDigit)
                ? Asset(assets, "index.html", "text/html; charset=utf-8") : TypedResults.NotFound())
            .WithName("OwnerLaunchPage").WithSummary("Open the reader shell for a new launch");
        app.MapGet("/app.js", (CancellationToken _) => Asset(assets, "app.js", "text/javascript; charset=utf-8"));
        app.MapGet("/app.css", (CancellationToken _) => Asset(assets, "app.css", "text/css; charset=utf-8"));
        app.MapGet("/media-worker.js", (CancellationToken _) => Asset(assets, "media-worker.js", "text/javascript; charset=utf-8"));

        app.MapPost("/api/v1/access/challenge", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var input = await ReadBodyAsync<ChallengeRequest>(request, cancellation);
            return TypedResults.Ok(new ChallengeResponse(access.CreateChallenge(input.Navigation, input.ProofDigest)));
        }).WithName("ChallengeOwnerLaunch").WithSummary("Create a tab challenge for native desktop approval");

        app.MapPost("/api/v1/access/bootstrap", async Task<Results<Ok<BrowserGrantResponse>, Accepted>> (
            HttpRequest request, CancellationToken cancellation) =>
        {
            var input = await ReadBodyAsync<BootstrapRequest>(request, cancellation);
            return access.Exchange(input.Navigation, input.Proof) is { } bearer
                ? TypedResults.Ok(new BrowserGrantResponse(bearer))
                : TypedResults.Accepted((string?)null);
        }).WithName("ExchangeOwnerLaunch").WithSummary("Exchange the approved tab proof for an in-memory grant");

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

    private static bool ExactHeader(HttpRequest request, string header, string expected) =>
        request.Headers[header] is { Count: 1 } values && string.Equals(values[0], expected, StringComparison.Ordinal);

    private static bool EndpointIsRemote(HttpContext context) =>
        context.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer);

    private static PhysicalFileHttpResult Asset(string root, string name, string type) => TypedResults.PhysicalFile(Path.Combine(root, name), type);

    private sealed record ChallengeRequest(string Navigation, string ProofDigest);
    private sealed record ChallengeResponse(string Code);
    private sealed record BootstrapRequest(string Navigation, string Proof);

    /// <summary>The separate in-memory grant returned only to the tab which exchanged the launch.</summary>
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
