using TeleVault.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class ArchiveWorkEndpoints
{
    internal static void MapArchiveWork(this WebApplication app, OwnerBrowserAccess access, WorkOperations operations)
    {
        var work = app.MapGroup("/api/v1/work");
        work.MapGet("", (HttpRequest request, long? account, long? after, bool? includeFinished, bool? downloadedOnly) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var jobs = operations.ReadJobs(grant, grant.Workspace, account, after ?? 0, includeFinished ?? true, downloadedOnly ?? false);
            return grant.Admit(() => TypedResults.Ok(jobs));
        }).WithName("ReadArchiveWork").WithSummary("List authorized archive jobs, with filters for current work or verified originals");

        work.MapGet("/snapshot", (HttpRequest request, long? account, long? after, bool? includeFinished) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var snapshot = operations.Snapshot(grant, grant.Workspace, account, after ?? 0, includeFinished ?? true);
            return grant.Admit(() => TypedResults.Ok(snapshot));
        }).WithName("SnapshotArchiveWork").WithSummary("Read archive jobs and their committed event cursor in one snapshot");

        work.MapPost("/{job:long}/retry", Results<NoContent, NotFound, Conflict> (HttpRequest request, long job, CancellationToken _) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return operations.Retry(grant, grant.Workspace, job) switch
            {
                RetryArchiveJob.Accepted => TypedResults.NoContent(),
                RetryArchiveJob.Missing => TypedResults.NotFound(),
                _ => TypedResults.Conflict(),
            };
        }).WithName("RetryArchiveWork").WithSummary("Start a new retry episode for an eligible archive job");

        work.MapPost("/{job:long}/recheck-storage", Results<NoContent, NotFound, Conflict> (HttpRequest request, long job, CancellationToken _) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            return operations.RecheckStorage(grant, grant.Workspace, job) switch
            {
                RetryArchiveJob.Accepted => TypedResults.NoContent(),
                RetryArchiveJob.Missing => TypedResults.NotFound(),
                _ => TypedResults.Conflict(),
            };
        }).WithName("RecheckOriginalStorage").WithSummary("Recheck free space for a waiting original download");
    }
}
