using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Browser;

internal static class OwnMessageCleanupEndpoints
{
    internal static void MapOwnMessageCleanup(this WebApplication app, OwnerBrowserAccess access, TelegramAccounts accounts)
    {
        var routes = app.MapGroup("/api/v1/reader/accounts/{account:long}/chats/{chat:long}/own-message-cleanup");

        routes.MapGet("/{id:guid?}", (HttpRequest request, long account, long chat, Guid? id) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return accounts.CleanupStatus(grant, new(grant.Workspace, account), chat, id) is { } status
                ? (IResult)TypedResults.Ok(status) : TypedResults.NoContent();
        }).WithName("ReadOwnMessageCleanup").WithSummary("Read the progress of a scoped own-message cleanup");

        routes.MapPost("/{id:guid}/confirm", async (HttpRequest request, long account, long chat, Guid id, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var confirmation = await BrowserAccessEndpoints.ReadBodyAsync<ConfirmOwnMessageCleanup>(request, cancellation);
            return TypedResults.Ok(accounts.ConfirmCleanup(grant, new(grant.Workspace, account), chat, id, confirmation));
        }).WithName("ConfirmOwnMessageCleanup").WithSummary("Confirm removal of the exact messages found for this cleanup");

        routes.MapDelete("/{id:guid}", (HttpRequest request, long account, long chat, Guid id) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return TypedResults.Ok(accounts.CancelCleanup(grant, new(grant.Workspace, account), chat, id));
        }).WithName("CancelOwnMessageCleanup").WithSummary("Stop upcoming removal batches in this cleanup");
    }
}
