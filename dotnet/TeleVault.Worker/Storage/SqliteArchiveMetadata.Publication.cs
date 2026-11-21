using System.Collections.Immutable;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    public bool TryAttachPublishedOriginal(MediaPublication claim, MediaManifest manifest) =>
        TryAttachPublishedOriginal(claim, manifest.Key, manifest.Length, manifest.Digest, expectedChecked: null);

    private bool TryAttachPublishedOriginal(MediaPublication claim, MediaObjectKey key, long length,
        ImmutableArray<byte> digest, long? expectedChecked)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            using var command = _writer.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$media", claim.Revision.Value);
            command.Parameters.AddWithValue("$job", claim.JobId);
            command.Parameters.AddWithValue("$attempt", claim.AttemptId);
            command.Parameters.AddWithValue("$epoch", claim.ProcessEpoch);
            command.Parameters.AddWithValue("$workspace", claim.Scope.WorkspaceId);
            command.Parameters.AddWithValue("$account", claim.Scope.AccountId);
            command.Parameters.AddWithValue("$generation", claim.Generation);
            command.Parameters.AddWithValue("$policy", claim.PolicyRevision);
            command.Parameters.AddWithValue("$control", claim.ControlRevision);
            command.Parameters.AddWithValue("$key", key.Value);
            command.Parameters.AddWithValue("$length", length);
            command.Parameters.AddWithValue("$digest", digest.ToArray());
            command.Parameters.AddWithValue("$live", HasLiveBulkClaim(claim.Scope, claim.AttemptId));
            command.Parameters.AddWithValue("$bulk_epoch", _bulkEpoch);
            command.Parameters.AddWithValue("$checked", (object?)expectedChecked ?? DBNull.Value);

            command.CommandText = """
                SELECT original.phase
                FROM retained_original AS original
                JOIN captured_media AS media ON media.id = original.media_id
                JOIN captured_observation AS observation ON observation.id = media.observation_id
                JOIN archive_jobs AS job ON job.id = original.job_id AND job.workspace_id = observation.workspace_id
                    AND job.account_id = observation.account_id
                JOIN work_attempt AS attempt ON attempt.job_id = job.id
                WHERE original.media_id = $media AND original.object_key = $key AND original.received = $length
                    AND original.manifest = $digest AND NOT original.damaged
                    AND job.id = $job AND job.kind = 3 AND job.workspace_id = $workspace AND job.account_id = $account
                    AND attempt.id = $attempt AND attempt.process_epoch = $epoch
                    AND attempt.generation = $generation AND attempt.policy_revision = $policy
                    AND (
                        (original.phase = 5 AND job.status = 7 AND attempt.result = 1)
                        OR (
                            original.phase IN (3, 4) AND job.status = 2 AND job.current_attempt = attempt.id
                            AND job.episode = attempt.episode AND attempt.result IS NULL
                            AND (CASE WHEN $checked IS NULL THEN $epoch <> $bulk_epoch AND attempt.expires_at > unixepoch()
                                ELSE $epoch = $bulk_epoch AND $live AND original.phase = 4 AND original.checked = $checked END)
                            AND EXISTS (
                                SELECT 1 FROM work_account AS control
                                JOIN chats AS chat ON chat.workspace_id = control.workspace_id AND chat.account_id = control.account_id
                                WHERE control.workspace_id = job.workspace_id AND control.account_id = job.account_id
                                    AND control.generation = $generation AND control.policy_revision = $policy
                                    AND control.control_revision = $control AND control.source_enabled AND NOT control.paused
                                    AND chat.id = observation.chat_id AND chat.selected
                            )
                        )
                    )
                """;
            object? phase = command.ExecuteScalar();
            if (phase is null)
                return false;
            if ((long)phase == 5)
                return true;

            command.CommandText = """
                UPDATE retained_original SET phase = 5, checked = received WHERE media_id = $media;
                UPDATE work_attempt SET result = 1 WHERE id = $attempt;
                UPDATE archive_jobs SET status = 7, progress = $length, failures = 0, wait_reason = NULL,
                    eligible_at = 0, current_attempt = NULL WHERE id = $job;
                """;
            command.ExecuteNonQuery();
            AppendNotification(transaction, claim.Scope, ArchiveResource.Work);
            transaction.Commit();
            return true;
        }
    }

    private static void AppendNotification(SqliteTransaction transaction, AccountArchive scope, ArchiveResource resource) =>
        AppendNotification(transaction, scope.WorkspaceId, scope.AccountId, resource);

    private static void AppendNotification(SqliteTransaction transaction, long workspace, long? account, ArchiveResource resource)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$workspace", workspace);
        command.Parameters.AddWithValue("$account", (object?)account ?? DBNull.Value);
        command.Parameters.AddWithValue("$resource", (int)resource);
        command.CommandText = """
            INSERT INTO browser_streams (workspace_id, epoch)
            VALUES ($workspace, lower(hex(randomblob(16))))
            ON CONFLICT(workspace_id) DO NOTHING;
            INSERT INTO browser_notifications (workspace_id, committed_at, account_id, resource)
            VALUES ($workspace, unixepoch(), $account, $resource);
            UPDATE browser_streams SET high_water = last_insert_rowid() WHERE workspace_id = $workspace;
            """;
        command.ExecuteNonQuery();
        PruneBrowserNotifications(transaction, workspace);
    }
}
