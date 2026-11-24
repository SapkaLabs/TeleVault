using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class WorkOperations(IArchiveMetadata archive, IBinaryStore store)
{
    internal IReadOnlyList<ArchiveJobView> ReadJobs(Principal principal, long workspace, long? account, long after) =>
        account is { } id
            ? AccessAdmission.InAccount(principal, new AccountArchive(workspace, id), () => archive.ReadArchiveJobs(workspace, account, after))
            : AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadArchiveJobs(workspace, null, after));

    internal ArchiveWorkSnapshot Snapshot(Principal principal, long workspace, long? account, long after) =>
        account is { } id
            ? AccessAdmission.InAccount(principal, new AccountArchive(workspace, id), () => archive.ReadWorkSnapshot(workspace, account, after))
            : AccessAdmission.InWorkspace(principal, workspace, () => archive.ReadWorkSnapshot(workspace, null, after));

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
