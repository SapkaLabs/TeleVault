using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Text.Json.Serialization;
using TeleVault.Application;
using TeleVault.Contracts;

namespace TeleVault.Worker.Browser;

internal static class ArchiveConnectionEndpoints
{
    internal static void MapArchiveConnections(this WebApplication app, OwnerBrowserAccess access,
        ArchiveConnections connections, string archiveId)
    {
        var routes = app.MapGroup("/api/v1/access/archive-connections");
        routes.MapGet("", (HttpRequest request) =>
            TypedResults.Ok(connections.List(access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request)))))
            .WithName("ListArchiveConnections").WithSummary("List the owner’s named archive connections");

        routes.MapPost("", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<CreateConnectionRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            var created = connections.Create(owner, input.Name, input.Chats);
            return TypedResults.Json(new { created.Connection, created.Credential, ArchiveId = archiveId }, statusCode: StatusCodes.Status201Created);
        }).WithName("CreateArchiveConnection").WithSummary("Create a read-only archive connection and return its credential once");

        routes.MapPut("/{id:guid}", async (Guid id, HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<UpdateConnectionRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            return TypedResults.Ok(connections.Update(owner, id, input.Revision, input.Name, input.Active, input.Chats));
        }).WithName("UpdateArchiveConnection").WithSummary("Edit or revoke a named archive connection");
    }

    /// <summary>The label and explicitly selected account and chat pairs for a new connection.</summary>
    private sealed record CreateConnectionRequest([property: JsonRequired] string Name, [property: JsonRequired] GrantedChat[] Chats);

    /// <summary>A revision-checked edit or permanent revocation of a named archive connection.</summary>
    private sealed record UpdateConnectionRequest([property: JsonRequired] long Revision, [property: JsonRequired] string Name,
        [property: JsonRequired] bool Active, [property: JsonRequired] GrantedChat[] Chats);
}
