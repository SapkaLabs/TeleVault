using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class ArchiveWorkEndpoints
{
    internal static void MapArchiveWork(this WebApplication app, OwnerBrowserAccess access, SqliteArchiveMetadata archive, IBinaryStore store)
    {
        var work = app.MapGroup("/api/v1/work");
        work.MapGet("", (HttpRequest request, long? account, long? after, CancellationToken _) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var jobs = archive.ReadArchiveJobs(grant.Workspace, account, after ?? 0);
            return grant.Admit(() => TypedResults.Ok(jobs));
        }).WithName("ReadArchiveWork").WithSummary("List the authorized workspace's durable archive jobs");

        work.MapGet("/snapshot", (HttpRequest request, long? account, long? after) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return grant.Admit(() => TypedResults.Ok(archive.ReadWorkSnapshot(grant.Workspace, account, after ?? 0)));
        }).WithName("SnapshotArchiveWork").WithSummary("Read archive jobs and their committed event cursor in one snapshot");

        work.MapPost("/{job:long}/retry", Results<NoContent, NotFound, Conflict> (HttpRequest request, long job, CancellationToken _) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return grant.Admit(() => archive.RetryJob(grant.Workspace, job)) switch
            {
                RetryArchiveJob.Accepted => TypedResults.NoContent(),
                RetryArchiveJob.Missing => TypedResults.NotFound(),
                _ => TypedResults.Conflict(),
            };
        }).WithName("RetryArchiveWork").WithSummary("Start a new retry episode for an eligible archive job");

        work.MapPost("/{job:long}/recheck-storage", Results<NoContent, NotFound, Conflict> (HttpRequest request, long job, CancellationToken _) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            long free;
            try { free = store.AvailableBytes; }
            catch (IOException) { return TypedResults.Conflict(); }
            return grant.Admit(() => archive.RecheckMediaStorage(grant.Workspace, job, free)) switch
            {
                RetryArchiveJob.Accepted => TypedResults.NoContent(),
                RetryArchiveJob.Missing => TypedResults.NotFound(),
                _ => TypedResults.Conflict(),
            };
        }).WithName("RecheckOriginalStorage").WithSummary("Recheck free space for a waiting original download");
    }
}
