using Microsoft.EntityFrameworkCore;
using TeleVault.Data;
using BlobId = TeleVault.Data.ArchiveKey<TeleVault.Data.Blob>;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveDatabase
{
    public void RestorePrunedOriginalRepairJobs(ArchiveDbContext db, AccountArchive scope, BlobId blob, ArchiveJobCondition condition)
    {
        db.Database.ExecuteSql($"""
            INSERT INTO ArchiveJob (
                WorkspaceId, AccountId, Id, Kind, Target, PeerId, MediaId, Status, Condition, Progress, Failures, EligibleAt, Episode
            )
            SELECT a.WorkspaceId, a.AccountId, a.JobId, {(int)ArchiveJobKind.Media}, 'media:' || a.MediaId,
                   m.PeerId, a.MediaId, {(int)ArchiveJobStatus.NeedsAttention}, {(int)condition}, a.Received, 0, 0, 1
            FROM MediaAcquisition a
            JOIN MediaRevision r ON (r.WorkspaceId, r.AccountId, r.Id) = (a.WorkspaceId, a.AccountId, a.MediaId)
            JOIN MessageObservationRow o ON (o.WorkspaceId, o.AccountId, o.Id) = (r.WorkspaceId, r.AccountId, r.ObservationId)
            JOIN Message m ON (m.WorkspaceId, m.AccountId, m.Id) = (o.WorkspaceId, o.AccountId, o.MessageId)
            WHERE (a.WorkspaceId, a.AccountId, a.BlobId) = ({scope.WorkspaceId}, {scope.AccountId}, {blob.Value})
              AND a.Phase = {(int)MediaRecoveryPhase.Available}
              AND NOT EXISTS (
                  SELECT 1 FROM ArchiveJob j
                  WHERE (j.WorkspaceId, j.AccountId, j.Id) = (a.WorkspaceId, a.AccountId, a.JobId)
              )
            """);
    }

    public void AddOriginalRepairNotificationChats(ArchiveDbContext db, AccountArchive scope, BlobId blob, long notification)
    {
        db.Database.ExecuteSql($"""
            INSERT INTO BrowserNotificationChat (WorkspaceId, AccountId, NotificationId, PeerId)
            SELECT DISTINCT a.WorkspaceId, a.AccountId, {notification}, m.PeerId
            FROM MediaAcquisition a
            JOIN MediaRevision r ON (r.WorkspaceId, r.AccountId, r.Id) = (a.WorkspaceId, a.AccountId, a.MediaId)
            JOIN MessageObservationRow o ON (o.WorkspaceId, o.AccountId, o.Id) = (r.WorkspaceId, r.AccountId, r.ObservationId)
            JOIN Message m ON (m.WorkspaceId, m.AccountId, m.Id) = (o.WorkspaceId, o.AccountId, o.MessageId)
            WHERE (a.WorkspaceId, a.AccountId, a.BlobId) = ({scope.WorkspaceId}, {scope.AccountId}, {blob.Value})
              AND a.Phase = {(int)MediaRecoveryPhase.Available}
            """);
    }
}
