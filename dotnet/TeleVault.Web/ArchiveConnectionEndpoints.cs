using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Text.Json.Serialization;
using TeleVault.Application;
using TeleVault.Contracts;

namespace TeleVault.Worker.Browser;

internal static class ArchiveConnectionEndpoints
{
    internal static void MapArchiveConnections(this WebApplication app, OwnerBrowserAccess access,
        ArchiveConnections connections)
    {
        const string path = "/api/v1/access/archive-connections";
        var routes = app.MapGroup(path);
        routes.MapGet("", (HttpRequest request) =>
        {
            var settings = connections.Settings(Owner(request));
            return TypedResults.Ok(new
            {
                settings.HasToken, settings.DefaultEnabled, settings.DefaultSourceId, settings.Sources,
                Endpoint = $"{request.Scheme}://{request.Host}{BrowserAccessEndpoints.McpPath}",
            });
        })
            .WithName("ReadArchiveSourceSettings").WithSummary("Read the user's MCP token status and named archive source settings");

        routes.MapPost("/token", (HttpRequest request) =>
            TypedResults.Ok(new { Token = connections.IssueToken(Owner(request)) }))
            .WithName("IssueArchiveMcpToken").WithSummary("Issue a token for the application user and revoke the previous token");

        routes.MapDelete("/token", (HttpRequest request) =>
        {
            connections.RevokeToken(Owner(request));
            return TypedResults.NoContent();
        }).WithName("RevokeArchiveMcpToken").WithSummary("Revoke the application user's MCP token");

        routes.MapPut("/default", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = Owner(request);
            var input = await BrowserAccessEndpoints.ReadBodyAsync<DefaultSourceRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            return TypedResults.Ok(new { Enabled = connections.SetDefault(owner, input.Enabled) });
        }).WithName("SetDefaultArchiveSource").WithSummary("Set whether Default shares the authorized archive");

        routes.MapPost("/sources", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = Owner(request);
            var input = await BrowserAccessEndpoints.ReadBodyAsync<CreateSourceRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            var source = connections.Create(owner, input.Name, input.Chats);
            return TypedResults.Created($"{path}/sources/{source.Id:D}", source);
        }).WithName("CreateArchiveSource").WithSummary("Create a custom archive data source");

        routes.MapPut("/sources/{id:guid}", async (Guid id, HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = Owner(request);
            var input = await BrowserAccessEndpoints.ReadBodyAsync<UpdateSourceRequest>(request, cancellation, BrowserAccessEndpoints.BodyLimit);
            return TypedResults.Ok(connections.Update(owner, id, input.Revision, input.Name, input.Chats));
        }).WithName("UpdateArchiveSource").WithSummary("Edit a custom archive data source's name and chats");

        Principal Owner(HttpRequest request) => access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
    }

    /// <summary>Whether to expose all authorized archived chats through Default.</summary>
    private sealed record DefaultSourceRequest([property: JsonRequired] bool Enabled);

    /// <summary>The label and selected account and chat pairs for a custom data source.</summary>
    private sealed record CreateSourceRequest([property: JsonRequired] string Name, [property: JsonRequired] GrantedChat[] Chats);

    /// <summary>A revision-checked edit of a custom data source.</summary>
    private sealed record UpdateSourceRequest([property: JsonRequired] long Revision, [property: JsonRequired] string Name,
        [property: JsonRequired] GrantedChat[] Chats);
}
