using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    internal IReadOnlyList<ArchiveJobView> ReadArchiveJobs(long workspace, long? account, long after)
    {
        if (workspace <= 0 || account is <= 0 || after < 0)
            throw new ArgumentException("Invalid archive work page.");

        using var connection = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = connection.BeginTransaction(deferred: true);
        return ReadArchiveJobs(snapshot, workspace, account, after);
    }

    internal ArchiveWorkSnapshot ReadWorkSnapshot(long workspace, long? account, long after)
    {
        if (workspace <= 0 || account is <= 0 || after < 0)
            throw new ArgumentException("Invalid archive work page.");

        using var connection = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = connection.BeginTransaction(deferred: true);
        return new ArchiveWorkSnapshot(ReadArchiveJobs(snapshot, workspace, account, after), ReadArchiveCursor(snapshot, workspace));
    }

    private static IReadOnlyList<ArchiveJobView> ReadArchiveJobs(SqliteTransaction snapshot, long workspace, long? account, long after)
    {
        using var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = """
            SELECT job.id, job.account_id, account.name, job.kind, job.status, job.wait_reason, job.progress, job.failures, job.eligible_at,
                COALESCE(owner.paused, 0), COALESCE(owner.source_enabled, 0), COALESCE(chat.selected, 1),
                original.media_id, original.safe_type
            FROM archive_jobs AS job
            JOIN accounts AS account ON account.workspace_id = job.workspace_id AND account.id = job.account_id
            LEFT JOIN work_account AS owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
            LEFT JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
            LEFT JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id AND chat.id = bound.chat_id
            LEFT JOIN retained_original AS original ON original.job_id = job.id AND original.phase = 5 AND NOT original.damaged
            WHERE job.workspace_id = $workspace AND job.id > $after AND ($account IS NULL OR job.account_id = $account)
            ORDER BY job.id LIMIT 100
            """;
        command.Parameters.AddWithValue("$workspace", workspace);
        command.Parameters.AddWithValue("$account", (object?)account ?? DBNull.Value);
        command.Parameters.AddWithValue("$after", after);
        using var rows = command.ExecuteReader();
        var jobs = new List<ArchiveJobView>();
        while (rows.Read())
            jobs.Add(ReadArchiveJob(rows));
        return jobs;
    }

    private static ArchiveJobView ReadArchiveJob(SqliteDataReader row)
    {
        var kind = (ArchiveJobKind)row.GetInt32(3);
        var status = (ArchiveJobStatus)row.GetInt32(4);
        ArchiveJobCondition? condition = row.IsDBNull(5) ? null : (ArchiveJobCondition)row.GetInt32(5);
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(status) || condition is { } wait && !Enum.IsDefined(wait))
            throw new InvalidDataException("An archive job has an invalid status.");

        if (kind != ArchiveJobKind.Projection && status is ArchiveJobStatus.Ready or ArchiveJobStatus.RetryScheduled or ArchiveJobStatus.Waiting)
        {
            if (row.GetBoolean(9) || !row.GetBoolean(11))
                status = ArchiveJobStatus.Paused;
            else if (!row.GetBoolean(10) && condition is null)
            {
                status = ArchiveJobStatus.Waiting;
                condition = ArchiveJobCondition.Authorization;
            }
        }

        var original = row.IsDBNull(12) ? null : new WorkOriginal(row.GetInt64(12),
            row.IsDBNull(13) ? null : ((OriginalPreviewType)row.GetInt32(13)).Mime());
        return new ArchiveJobView(row.GetInt64(0), row.GetInt64(1), row.GetString(2), kind, status, condition,
            row.GetInt64(6), row.GetInt32(7), row.GetInt64(8), original);
    }

    internal RetryArchiveJob RetryJob(long workspace, long job)
    {
        if (workspace <= 0 || job <= 0)
            throw new ArgumentException("Invalid archive job.");

        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            using var command = _writer.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT job.account_id, job.status IN (5, 6) AND COALESCE(job.wait_reason, 0) <> 7 AND
                    (job.kind = 1 OR EXISTS (
                        SELECT 1 FROM work_account AS owner JOIN work_chat AS bound ON bound.job_id = job.id
                            AND bound.workspace_id = owner.workspace_id AND bound.account_id = owner.account_id
                        JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id
                            AND chat.id = bound.chat_id
                        WHERE owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
                            AND owner.source_enabled AND NOT owner.paused AND chat.selected
                    ))
                FROM archive_jobs AS job WHERE job.workspace_id = $workspace AND job.id = $job
                """;
            command.Parameters.AddWithValue("$workspace", workspace);
            command.Parameters.AddWithValue("$job", job);
            long account;
            using (var row = command.ExecuteReader())
            {
                if (!row.Read())
                    return RetryArchiveJob.Missing;
                if (!row.GetBoolean(1))
                    return RetryArchiveJob.Blocked;
                account = row.GetInt64(0);
            }

            command.CommandText = """
                UPDATE archive_jobs SET status = 1, failures = 0, episode = episode + 1,
                    wait_reason = NULL, eligible_at = 0, current_attempt = NULL
                WHERE workspace_id = $workspace AND id = $job
                """;
            command.ExecuteNonQuery();
            AppendNotification(transaction, workspace, account, ArchiveResource.Work);
            transaction.Commit();
            return RetryArchiveJob.Accepted;
        }
    }
}
