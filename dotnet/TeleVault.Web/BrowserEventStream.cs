using TeleVault.Application;
using TeleVault.Contracts;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal sealed class BrowserEventStream(ReaderOperations operations, OwnerBrowserAccess access)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _instanceSlots = new(8);

    internal void Map(WebApplication app) => app.MapGet("/api/v1/events", RunAsync)
        .WithName("ReplayCommittedArchiveEvents").WithSummary("Replay authorized archive invalidations from a saved snapshot cursor")
        .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").Produces(StatusCodes.Status410Gone);

    private async Task RunAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(context.Request));
        if (ReadCursor(context.Request.Query) is not { } cursor)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        if (!_instanceSlots.Wait(0))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        try
        {
            using var stream = grant.OpenStream();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stream.Revoked);
            var page = operations.ReplayAfter(grant, grant.Workspace, cursor);
            if (page is ArchiveReplay.Rejected rejected)
            {
                context.Response.StatusCode = StatusFor(rejected.Reason);
                return;
            }

            context.Response.ContentType = "text/event-stream";
            var options = context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
            try
            {
                await SendAsync(context, grant, ": connected\n\n", stopped.Token);
                long heartbeat = Stopwatch.GetTimestamp();
                while (true)
                {
                    if (page is ArchiveReplay.Rejected nextRejection)
                    {
                        string reason = nextRejection.Reason == ReplayRejection.SlowReader ? "slow_reader" : "retention_or_epoch";
                        await SendAsync(context, grant, $"event: resnapshot\ndata: {reason}\n\n", stopped.Token);
                        return;
                    }

                    var available = (ArchiveReplay.Available)page;
                    var events = available.Events;
                    foreach (var item in events)
                    {
                        string envelope = JsonSerializer.Serialize(item, options);
                        string id = item.Cursor.Sequence.ToString(CultureInfo.InvariantCulture);
                        await SendAsync(context, grant, $"event: archive\nid: {id}\ndata: {envelope}\n\n", stopped.Token);
                    }
                    cursor = available.Through;

                    if (events.IsEmpty)
                    {
                        await Task.Delay(PollInterval, stopped.Token);
                        if (Stopwatch.GetElapsedTime(heartbeat) >= HeartbeatInterval)
                        {
                            await SendAsync(context, grant, ": connected\n\n", stopped.Token);
                            heartbeat = Stopwatch.GetTimestamp();
                        }
                    }

                    var after = cursor;
                    page = operations.ReplayAfter(grant, grant.Workspace, after);
                }
            }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested)
            {
            }
            catch (BrowserAccessExpiredException) when (context.Response.HasStarted)
            {
            }
            catch (Exception error) when (context.Response.HasStarted && error is IOException or TimeoutException)
            {
                context.Abort();
            }
        }
        finally
        {
            _instanceSlots.Release();
        }
    }

    private static async Task SendAsync(HttpContext context, Principal grant, string frame, CancellationToken cancellation)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(frame);
        if (bytes.Length > 16 * 1024)
            throw new InvalidDataException("The committed browser event exceeded its envelope limit.");
        // Admit the frame under the grant lock. The network write never holds that lock or a SQLite transaction.
        grant.Admit(() => true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(WriteTimeout);
        try
        {
            await context.Response.Body.WriteAsync(bytes, deadline.Token);
            await context.Response.Body.FlushAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("The browser event connection stopped accepting writes.");
        }
    }

    private static ArchiveCursor? ReadCursor(IQueryCollection query)
    {
        if (query.Count != 4 || query["archive"] is not { Count: 1 } archive || query["epoch"] is not { Count: 1 } epoch ||
            query["workspace"] is not { Count: 1 } workspace || query["sequence"] is not { Count: 1 } sequence ||
            !long.TryParse(workspace[0], NumberStyles.None, CultureInfo.InvariantCulture, out long workspaceId) ||
            !long.TryParse(sequence[0], NumberStyles.None, CultureInfo.InvariantCulture, out long position))
            return null;
        return new ArchiveCursor(archive[0] ?? string.Empty, epoch[0] ?? string.Empty, workspaceId, position);
    }

    private static int StatusFor(ReplayRejection rejection) => rejection switch
    {
        ReplayRejection.Malformed => StatusCodes.Status400BadRequest,
        ReplayRejection.Foreign => StatusCodes.Status403Forbidden,
        ReplayRejection.Future => StatusCodes.Status409Conflict,
        ReplayRejection.Expired or ReplayRejection.SlowReader => StatusCodes.Status410Gone,
        _ => throw new ArgumentOutOfRangeException(nameof(rejection)),
    };
}
