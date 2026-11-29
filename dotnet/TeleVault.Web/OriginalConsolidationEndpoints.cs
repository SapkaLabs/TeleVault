using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TeleVault.Application;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class OriginalConsolidationEndpoints
{
    internal static void MapOriginalConsolidation(this WebApplication app, OwnerBrowserAccess access, OriginalConsolidation operation)
    {
        var scope = app.MapGroup("/api/v1/work/accounts/{account:long:min(1)}/original-consolidation");
        scope.MapGet("", async (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var target = new AccountArchive(principal.Workspace, account);
            return TypedResults.Ok(await Task.Run(() => operation.Run(principal, target, false, cancellation), cancellation));
        }).WithName("InventoryArchiveOriginals").WithSummary("Verify original file candidates and report potential savings");

        scope.MapPost("", async Task<Results<Ok<OriginalConsolidationReport>, Conflict>> (
            HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var target = new AccountArchive(principal.Workspace, account);
            try
            {
                return TypedResults.Ok(await Task.Run(() => operation.Run(principal, target, true, cancellation), cancellation));
            }
            catch (OriginalConsolidationBusyException)
            {
                return TypedResults.Conflict();
            }
        }).WithName("ConsolidateArchiveOriginals").WithSummary("Share verified identical originals and reclaim unreferenced files");
    }
}
