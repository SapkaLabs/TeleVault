using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class ArchiveChatExportEndpoints
{
    internal static void MapArchiveChatExports(this WebApplication app, OwnerBrowserAccess access, PreparedChatExports exports)
    {
        var routes = app.MapGroup("/api/v1/reader/accounts/{account:long}/chats/{chat:long}/exports");
        routes.MapGet("", (HttpRequest request, long account, long chat) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var options = exports.Options(grant, new(grant.Workspace, account), chat);
            return grant.Admit(() => TypedResults.Ok(options));
        }).WithName("ReadChatExportOptions").WithSummary("Read authorized formats and date defaults for a chat export");

        routes.MapPost("", async (HttpRequest request, long account, long chat, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var selection = await BrowserAccessEndpoints.ReadBodyAsync<ChatExportSelection>(request, cancellation, 2048);
            try
            {
                var receipt = exports.Stage(grant, new(grant.Workspace, account), chat, selection, cancellation);
                return (IResult)TypedResults.Created(
                    FormattableString.Invariant($"/api/v1/reader/accounts/{account}/chats/{chat}/exports/{receipt.Id:D}"), receipt);
            }
            catch (ChatExportLimitException error)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, detail: error.Message);
            }
        }).WithName("PrepareChatExport").WithSummary("Prepare a complete authorized snapshot before making it available for download")
            .Produces<ChatExportReceipt>(StatusCodes.Status201Created).Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).Produces(StatusCodes.Status429TooManyRequests);

        routes.MapMethods("/{id:guid}", [HttpMethods.Head], (HttpRequest request, long account, long chat, Guid id) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            exports.Check(grant, new(grant.Workspace, account), chat, id);
            return TypedResults.NoContent();
        }).WithName("CheckPreparedChatExport").WithSummary("Check that the current tab may still download a prepared export");

        routes.MapDelete("/{id:guid}", (HttpRequest request, long account, long chat, Guid id) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            exports.Discard(grant, new(grant.Workspace, account), chat, id);
            return TypedResults.NoContent();
        }).WithName("DiscardPreparedChatExport").WithSummary("Release an unused prepared export");

        routes.MapGet("/{id:guid}", async (HttpContext context, long account, long chat, Guid id, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(context.Request));
            using var export = exports.Take(grant, new(grant.Workspace, account), chat, id);
            context.Response.ContentType = export.Receipt.Format == ChatExportFormat.HtmlZip ? "application/zip" : "application/json";
            context.Response.ContentLength = export.Receipt.Length;
            context.Response.Headers[HeaderNames.ContentDisposition] = $"attachment; filename=\"{export.Receipt.FileName}\"";
            try
            {
                await export.DeliverAsync(grant, context.Response.Body, cancellation);
            }
            catch (Exception error) when (context.Response.HasStarted &&
                error is OperationCanceledException or IOException or BrowserAccessExpiredException or KeyNotFoundException)
            {
                context.Abort();
            }
            catch (Exception error)
            {
                context.Response.ContentType = null;
                context.Response.ContentLength = null;
                context.Response.Headers.Remove(HeaderNames.ContentDisposition);
                if (error is OperationCanceledException && export.Revoked.IsCancellationRequested)
                    throw new BrowserAccessExpiredException();
                throw;
            }
        }).WithName("DownloadPreparedChatExport").WithSummary("Stream a prepared export after rechecking the current account grant");
    }
}
