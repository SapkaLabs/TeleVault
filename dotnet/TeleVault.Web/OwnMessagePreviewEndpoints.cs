using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class OwnMessagePreviewEndpoints
{
    private const string ProgressMediaType = "application/x-ndjson";

    internal static void MapOwnMessagePreview(this WebApplication app, OwnerBrowserAccess access, OwnMessagePreviewOperations operations)
    {
        app.MapPost("/api/v1/reader/accounts/{account:long}/chats/{chat:long}/own-message-preview",
            async (HttpContext context, long account, long chat, bool? cleanup, CancellationToken cancellation) =>
            {
                var request = context.Request;
                var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
                var selection = await BrowserAccessEndpoints.ReadBodyAsync<OwnMessagePreviewSelection>(request, cancellation);
                var scope = new AccountArchive(grant.Workspace, account);
                if (request.GetTypedHeaders().Accept.Any(value => value.MediaType.Equals(ProgressMediaType, StringComparison.OrdinalIgnoreCase)))
                    await WritePreviewAsync(context, operations, grant, scope, chat, selection, cleanup == true, cancellation);
                else
                    await TypedResults.Ok(await operations.PreviewAsync(grant, scope, chat, selection, cancellation,
                        cleanup: cleanup == true)).ExecuteAsync(context);
            }).WithName("PreviewOwnMessageRemoval")
            .WithSummary("Read a connected account's own Telegram messages in one selected group and check archive coverage")
            .Produces<OwnMessagePreviewResponse>(additionalContentTypes: [ProgressMediaType])
            .Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound).Produces(StatusCodes.Status409Conflict);
    }

    private static async Task WritePreviewAsync(HttpContext context, OwnMessagePreviewOperations operations,
        Principal grant, AccountArchive scope, long chat, OwnMessagePreviewSelection selection, bool cleanup, CancellationToken cancellation)
    {
        using var lease = grant.OpenStream();
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lease.Revoked);
        var samples = Channel.CreateBounded<OwnMessageDiscoveryProgress>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var options = context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var preview = PreviewAsync();
        bool delivered = false;
        try
        {
            await foreach (var progress in samples.Reader.ReadAllAsync(stopped.Token))
                await WriteFrameAsync(new PreviewFrame.Progress(progress.Matches, progress.RetryAt));
            await WriteFrameAsync(new PreviewFrame.Complete(await preview));
            delivered = true;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && lease.Revoked.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
                throw new BrowserAccessExpiredException();
            // End the stream without a result when its grant is revoked.
        }
        finally
        {
            await stopped.CancelAsync();
            await ((Task)preview).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!delivered && preview.IsCompletedSuccessfully && preview.Result is OwnMessagePreviewResponse.Read { Cleanup: { } id })
                operations.AbandonCleanup(scope, chat, id);
        }

        async Task<OwnMessagePreviewResponse> PreviewAsync()
        {
            try
            {
                return await operations.PreviewAsync(grant, scope, chat, selection, stopped.Token,
                    progress => samples.Writer.TryWrite(progress), cleanup);
            }
            finally
            {
                samples.Writer.TryComplete();
            }
        }

        async Task WriteFrameAsync(PreviewFrame frame)
        {
            AccessAdmission.InAccount(grant, scope, () => true, WorkspaceRole.Owner);
            stopped.Token.ThrowIfCancellationRequested();
            if (!context.Response.HasStarted)
                context.Response.ContentType = ProgressMediaType;
            await context.Response.WriteAsync(JsonSerializer.Serialize(frame, options) + "\n", stopped.Token);
        }
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(PreviewFrame.Progress), "progress")]
    [JsonDerivedType(typeof(PreviewFrame.Complete), "complete")]
    private abstract record PreviewFrame
    {
        internal sealed record Progress(int Matches, DateTimeOffset? RetryAt) : PreviewFrame;
        internal sealed record Complete(OwnMessagePreviewResponse Preview) : PreviewFrame;
    }
}
