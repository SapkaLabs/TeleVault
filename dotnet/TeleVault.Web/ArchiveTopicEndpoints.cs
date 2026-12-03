using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TeleVault.Application;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class ArchiveTopicEndpoints
{
    private const string Path = "/api/v1/access/archive-topics";

    internal static void MapArchiveTopics(this WebApplication app, OwnerBrowserAccess access, ArchiveTopics topics)
    {
        var routes = app.MapGroup(Path);
        routes.MapGet("", (HttpRequest request) =>
            TypedResults.Ok(topics.List(access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request)))))
            .WithName("ListArchiveTopics").WithSummary("List the owner's tracked archive topics");

        routes.MapGet("/{id:guid}", Results<Ok<ArchiveTopicSummary>, NotFound> (Guid id, HttpRequest request) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var topic = topics.List(owner).SingleOrDefault(topic => topic.Id == id);
            return topic is null ? TypedResults.NotFound() : TypedResults.Ok(topic);
        }).WithName("GetArchiveTopic").WithSummary("Get an owned archive topic");

        routes.MapPost("", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<CreateTopicRequest>(request, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var topic = topics.Create(owner, input.Name, input.Connections);
            return TypedResults.Created($"{Path}/{topic.Id:D}", topic);
        }).WithName("CreateArchiveTopic").WithSummary("Track a topic for explicitly selected archive connections");

        routes.MapPost("/{id:guid}/delivered-answer", async (Guid id, HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<RecordDeliveredAnswerRequest>(request, cancellation, 128 * 1024);
            topics.RecordDelivered(owner, id, input.Confirmation, input.Sources, cancellation);
            return TypedResults.NoContent();
        }).WithName("RecordArchiveTopicDeliveredAnswer").WithSummary("Confirm an answer already delivered to the owner");

        routes.MapDelete("/{id:guid}", (Guid id, HttpRequest request, CancellationToken cancellation) =>
        {
            var owner = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            cancellation.ThrowIfCancellationRequested();
            topics.Forget(owner, id);
            return TypedResults.NoContent();
        }).WithName("ForgetArchiveTopic").WithSummary("Forget the topic and delete its saved comparison record");
    }

    /// <summary>The owner's name and exact source selection for a tracked topic.</summary>
    private sealed record CreateTopicRequest(string Name, Guid[] Connections);

    /// <summary>An explicit receipt identifier and the source claims the owner confirms receiving.</summary>
    private sealed record RecordDeliveredAnswerRequest(Guid Confirmation, TopicDeliveryInput[] Sources);
}
