using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Assistant;

internal static class ArchiveMcpHttpEndpoint
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static void MapArchiveMcp(this WebApplication app, ArchiveMcpSession server) =>
        app.MapPost(BrowserAccessEndpoints.McpPath, (HttpContext context) => PostAsync(context, server));

    private static async Task PostAsync(HttpContext context, ArchiveMcpSession server)
    {
        var request = context.Request;
        var response = context.Response;
        var credential = Credential(request);
        using var principal = Authenticate(credential, server);
        if (principal is null)
        {
            response.StatusCode = StatusCodes.Status401Unauthorized;
            response.Headers.WWWAuthenticate = "Bearer";
            return;
        }
        if (!request.HasJsonContentType())
        {
            response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }

        using var authorized = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, principal.Revoked);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(authorized.Token);
        read.CancelAfter(TimeSpan.FromSeconds(5));
        string version = Header(request, "MCP-Protocol-Version") ?? ArchiveMcpSession.DefaultHttpVersion;
        try
        {
            using var payload = await ReadRpcAsync(request.Body, read.Token);
            await server.RespondAsync(payload.RootElement, credential!, version, WriteAsync, authorized.Token, HeadersMatch);
        }
        catch (JsonException)
        {
            await WriteAsync(StatusCodes.Status400BadRequest, ArchiveMcpSession.Error(null, -32700, "Invalid JSON"), authorized.Token);
        }
        catch (OperationCanceledException) when (authorized.IsCancellationRequested)
        {
            context.Abort();
        }
        catch (OperationCanceledException) when (!response.HasStarted && read.IsCancellationRequested)
        {
            response.StatusCode = StatusCodes.Status408RequestTimeout;
        }

        bool HeadersMatch(string method, string? name) => Header(request, "Mcp-Method") == method &&
            (name is null || name.Length != 0 && DecodeName(Header(request, "Mcp-Name")) == name);

        async Task WriteAsync(int status, string? body, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            response.StatusCode = status;
            if (body is null)
                return;
            response.ContentType = "application/json";
            await response.WriteAsync(body, cancellation);
        }
    }

    private static async Task<JsonDocument> ReadRpcAsync(Stream body, CancellationToken cancellation)
    {
        try
        {
            return await JsonDocument.ParseAsync(body, ArchiveMcpSession.DocumentOptions, cancellation);
        }
        catch (InvalidOperationException error)
        {
            // Duplicate-property validation also decodes escaped property names.
            throw new JsonException("Invalid JSON property name.", error);
        }
    }

    private static PrincipalStreamLease? Authenticate(string? credential, ArchiveMcpSession server)
    {
        try
        {
            return credential is null ? null : server.OpenConnection(credential);
        }
        catch (ArchiveConnectionUnavailableException)
        {
            return null;
        }
    }

    private static string? Credential(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(Header(request, "Authorization"), out var value) &&
        string.Equals(value.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ? value.Parameter : null;

    private static string? Header(HttpRequest request, string name) => request.Headers.TryGetValue(name, out var values)
        ? values.Count == 1 ? values[0] : string.Empty
        : null;

    private static string? DecodeName(string? value)
    {
        const string prefix = "=?base64?";
        const string suffix = "?=";
        if (value is null || !value.StartsWith(prefix, StringComparison.Ordinal) || !value.EndsWith(suffix, StringComparison.Ordinal))
            return value;
        if (value.Length < prefix.Length + suffix.Length)
            return null;
        try
        {
            return StrictUtf8.GetString(Convert.FromBase64String(value[prefix.Length..^suffix.Length]));
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            return null;
        }
    }
}
