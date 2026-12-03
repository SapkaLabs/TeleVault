using Microsoft.EntityFrameworkCore;
using TeleVault.Data;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveDatabase
{
    public IReadOnlyList<OriginalDuplicateGroup> ReadOriginalDuplicateGroups(ArchiveDbContext db, AccountArchive scope,
        OriginalDuplicateGroup? after, int limit) =>
        // Available = 5, Complete = 7, Cancelled = 8. The literal availability predicate matches the SQLite partial index.
        db.Database.SqlQuery<OriginalDuplicateGroup>($"""
            SELECT acquisition.Received AS Length, COUNT(DISTINCT acquisition.BlobId) AS Paths
            FROM MediaAcquisition AS acquisition
            JOIN Blob AS blob ON (blob.WorkspaceId, blob.AccountId, blob.Id) =
                (acquisition.WorkspaceId, acquisition.AccountId, acquisition.BlobId)
            WHERE acquisition.WorkspaceId = {scope.WorkspaceId} AND acquisition.AccountId = {scope.AccountId}
                AND acquisition.Phase = 5 AND acquisition.Damaged = 0 AND blob.Retired = 0
                AND acquisition.Received > {after?.Length ?? -1}
                AND NOT EXISTS (
                    SELECT 1 FROM MediaAcquisition AS reference
                    LEFT JOIN ArchiveJob AS job ON (job.WorkspaceId, job.AccountId, job.Id) =
                        (reference.WorkspaceId, reference.AccountId, reference.JobId)
                    WHERE (reference.WorkspaceId, reference.AccountId, reference.BlobId) =
                        (acquisition.WorkspaceId, acquisition.AccountId, acquisition.BlobId)
                        AND (reference.Phase <> 5 OR reference.Damaged <> 0 OR job.Status NOT IN (7, 8))
                )
            GROUP BY acquisition.Received
            HAVING COUNT(DISTINCT acquisition.BlobId) > 1
            ORDER BY acquisition.Received LIMIT {limit}
            """).ToArray();
}
