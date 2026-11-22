namespace TeleVault.Worker.Storage;

internal sealed record AccountArchive
{
    internal AccountArchive(long workspaceId, long accountId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(accountId);
        WorkspaceId = workspaceId;
        AccountId = accountId;
    }

    internal long WorkspaceId { get; }
    internal long AccountId { get; }
}

internal readonly record struct MediaRevisionId
{
    internal MediaRevisionId(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    internal long Value { get; }
}

internal sealed record MediaPublication(
    AccountArchive Scope, MediaRevisionId Revision, long JobId, long AttemptId, string ProcessEpoch,
    long Generation, long PolicyRevision, long ControlRevision);
