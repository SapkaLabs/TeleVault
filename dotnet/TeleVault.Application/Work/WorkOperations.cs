using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class WorkOperations(IArchiveMetadata archive, IBinaryStore store)
{
    internal IReadOnlyList<ArchiveJobView> ReadJobs(Principal principal, long workspace, long? account, long after,
        bool includeFinished = true, bool downloadedOnly = false) =>
        Read(principal, workspace, new(account, after, includeFinished, downloadedOnly), archive.ReadArchiveJobs);

    internal ArchiveWorkSnapshot Snapshot(Principal principal, long workspace, long? account, long after, bool includeFinished = true) =>
        Read(principal, workspace, new(account, after, includeFinished), archive.ReadWorkSnapshot);

    private static T Read<T>(Principal principal, long workspace, ArchiveWorkQuery query, Func<long, long, ArchiveWorkQuery, T> read) =>
        query.Account is { } id
            ? AccessAdmission.InAccount(principal, new AccountArchive(workspace, id), () => read(workspace, principal.ApplicationUser, query))
            : AccessAdmission.InWorkspace(principal, workspace, () => read(workspace, principal.ApplicationUser, query));

    internal RetryArchiveJob Retry(Principal principal, long workspace, long job) =>
        AccessAdmission.InWorkspace(principal, workspace, () => archive.RetryJob(workspace, job), WorkspaceRole.Operator);

    internal RetryArchiveJob RecheckStorage(Principal principal, long workspace, long job)
    {
        AccessAdmission.InWorkspace(principal, workspace, () => true, WorkspaceRole.Operator);
        long free;
        try { free = store.AvailableBytes; }
        catch (IOException) { return RetryArchiveJob.Blocked; }
        return AccessAdmission.InWorkspace(principal, workspace, () => archive.RecheckMediaStorage(workspace, job, free), WorkspaceRole.Operator);
    }
}
