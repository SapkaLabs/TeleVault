using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed record TelegramHistoryClaim(LiveCaptureAuthority Authority, long Job, long Attempt,
    TelegramHistoryRequest Request, bool Backfill);

internal sealed partial class SqliteArchiveMetadata
{

    internal TelegramHistoryClaim? TryClaimTelegramHistory(LiveCaptureAuthority authority)
    {
        lock (_writes)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, authority.Scope);
            if (!writer.HasAuthority(authority))
                return null;

            RecoverInterruptedBulkClaims(transaction, writer, authority.Scope, now);

            long job;
            bool backfill;
            TelegramHistoryRequest request;
            using (var select = writer.Command("""
                SELECT job.id, job.kind = 4, source.peer_kind, source.peer_id,
                    COALESCE(page.next_before, 0), COALESCE(page.upper_bound, 0)
                FROM archive_jobs AS job JOIN work_chat AS bound ON bound.job_id = job.id
                    AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
                JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
                    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
                JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
                    AND source.chat_id = bound.chat_id
                LEFT JOIN history_page AS page ON page.job_id = job.id
                WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 4)
                    AND (job.status = 1 OR job.status = 3 AND job.eligible_at <= $now
                        OR job.status = 4 AND job.wait_reason IN (1, 2, 5) AND job.eligible_at <= $now)
                    AND (SELECT count(*) FROM archive_jobs WHERE status = 2) < 2
                    AND NOT EXISTS (SELECT 1 FROM archive_jobs AS running WHERE running.status = 2
                        AND (running.workspace_id = $workspace AND running.account_id = $account OR running.kind = 4 AND job.kind = 4))
                ORDER BY job.id LIMIT 1
                """, ("$now", now)))
            using (var row = select.ExecuteReader())
            {
                if (!row.Read())
                {
                    transaction.Commit();
                    return null;
                }
                job = row.GetInt64(0);
                backfill = row.GetBoolean(1);
                request = new TelegramHistoryRequest(new TelegramPeer((TelegramPeerKind)row.GetInt32(2), row.GetInt64(3)),
                    row.GetInt32(4), row.GetInt32(5));
            }

            long attempt = StartBulkClaim(writer, authority, job);
            AppendNotification(transaction, authority.Scope, ArchiveResource.Work);
            transaction.Commit();
            RememberBulkClaim(authority.Scope, attempt);
            return new TelegramHistoryClaim(authority, job, attempt, request, backfill);
        }
    }

    internal bool TryCommitTelegramHistory(TelegramHistoryClaim claim, TelegramHistoryPage page)
    {
        ValidateHistoryPage(claim.Request, page);
        lock (_writes)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, claim.Authority.Scope);
            if (!OwnsHistoryClaim(writer, claim))
                return false;

            if (!page.Inputs.IsEmpty)
            {
                long batch = writer.BeginBatch(claim.Authority, Guid.NewGuid().ToByteArray(), receipt: null, observed: now,
                    origin: claim.Backfill ? 2 : 3);
                bool changed = false;
                bool ambiguous = false;
                for (int ordinal = 0; ordinal < page.Inputs.Length; ordinal++)
                {
                    var result = writer.RecordInput(batch, ordinal, page.Inputs[ordinal], history: true);
                    changed |= result == InputOutcome.Captured;
                    ambiguous |= result == InputOutcome.Unresolved;
                }
                if (ambiguous)
                    writer.RecordCoverage(batch, now, CaptureCoverage.Ambiguous);
                if (changed || ambiguous)
                    AppendNotification(transaction, claim.Authority.Scope, ArchiveResource.Archive);
            }

            using var command = writer.Command("""
                INSERT INTO history_page (job_id, next_before, upper_bound) VALUES ($job, $before, $bound)
                ON CONFLICT (job_id) DO UPDATE SET next_before = excluded.next_before, upper_bound = excluded.upper_bound;
                UPDATE work_attempt SET result = CASE WHEN $complete THEN 1 ELSE 2 END WHERE id = $attempt;
                UPDATE archive_jobs SET status = CASE WHEN $complete THEN 7 ELSE 1 END, current_attempt = NULL,
                    progress = progress + CASE WHEN $complete THEN 0 ELSE 1 END, failures = 0, eligible_at = 0,
                    episode = episode + CASE WHEN $complete THEN 0 ELSE 1 END WHERE id = $job;
                """, ("$job", claim.Job), ("$attempt", claim.Attempt), ("$before", page.NextBefore),
                ("$bound", page.UpperBound), ("$complete", page.NextBefore == 0));
            command.ExecuteNonQuery();
            AppendNotification(transaction, claim.Authority.Scope, ArchiveResource.Work);
            transaction.Commit();
            return true;
        }
    }

    internal void RetryTelegramHistory(TelegramHistoryClaim claim, DateTimeOffset retryAt, ArchiveJobCondition? condition = null)
    {
        lock (_writes)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, claim.Authority.Scope);
            if (!OwnsHistoryClaim(writer, claim))
                return;
            using var command = writer.Command("SELECT failures FROM archive_jobs WHERE id = $job", ("$job", claim.Job));
            int failures = checked((int)(long)command.ExecuteScalar()!);
            bool attention = failures >= BulkRetryDelays.Length;
            command.CommandText = """
                UPDATE work_attempt SET result = $result WHERE id = $attempt;
                UPDATE archive_jobs SET status = $status, current_attempt = NULL,
                    failures = CASE WHEN $reason IS NULL THEN min(failures + 1, 5) ELSE failures END,
                    wait_reason = $reason, eligible_at = $eligible WHERE id = $job;
                """;
            command.Parameters.AddWithValue("$attempt", claim.Attempt);
            command.Parameters.AddWithValue("$status", condition.HasValue ? 4 : attention ? 5 : 3);
            command.Parameters.AddWithValue("$result", condition.HasValue ? 4 : 3);
            command.Parameters.AddWithValue("$reason", (object?)(int?)condition ?? DBNull.Value);
            command.Parameters.AddWithValue("$eligible", condition.HasValue ? retryAt.ToUnixTimeSeconds()
                : attention ? 0 : Math.Max(retryAt.ToUnixTimeSeconds(), BulkRetryAt(now, failures)));
            command.ExecuteNonQuery();
            AppendNotification(transaction, claim.Authority.Scope, ArchiveResource.Work);
            transaction.Commit();
        }
    }

    private bool OwnsHistoryClaim(CaptureWriter writer, TelegramHistoryClaim claim)
    {
        if (!HasLiveBulkClaim(claim.Authority.Scope, claim.Attempt) || !writer.HasAuthority(claim.Authority))
            return false;
        using var command = writer.Command("""
            SELECT 1 FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
            JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
            JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
                AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
            JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
                AND source.chat_id = bound.chat_id
            LEFT JOIN history_page AS page ON page.job_id = job.id
            WHERE job.id = $job AND job.workspace_id = $workspace AND job.account_id = $account AND job.status = 2
                AND attempt.id = $attempt AND attempt.job_id = job.id AND attempt.process_epoch = $epoch
                AND attempt.generation = $generation AND attempt.policy_revision = $policy
                AND attempt.result IS NULL AND attempt.episode = job.episode
                AND source.peer_kind = $kind AND source.peer_id = $peer
                AND COALESCE(page.next_before, 0) = $before AND COALESCE(page.upper_bound, 0) = $bound
            """, ("$job", claim.Job), ("$attempt", claim.Attempt), ("$epoch", _bulkEpoch),
            ("$generation", claim.Authority.Generation), ("$policy", claim.Authority.PolicyRevision),
            ("$kind", (int)claim.Request.Peer.Kind), ("$peer", claim.Request.Peer.Id), ("$before", claim.Request.Before),
            ("$bound", claim.Request.UpperBound));
        return command.ExecuteScalar() is 1L;
    }

    private static void ValidateHistoryPage(TelegramHistoryRequest expected, TelegramHistoryPage page)
    {
        if (page.Request != expected || page.Inputs.IsDefault || page.Inputs.Length > TelegramHistory.PageSize ||
            page.UpperBound < 0 || expected.UpperBound != 0 && page.UpperBound != expected.UpperBound ||
            page.NextBefore < 0 || page.NextBefore > page.UpperBound ||
            (page.NextBefore == 0) != page.Inputs.IsEmpty ||
            page.NextBefore != 0 && expected.Before != 0 && page.NextBefore >= expected.Before)
            throw new InvalidDataException("Invalid Telegram history continuation.");
        foreach (var input in page.Inputs)
        {
            if (input is MessageObservation { Transition: null } observation && observation.Peer == expected.Peer &&
                observation.MessageId > 0 && observation.MessageId <= page.UpperBound &&
                (expected.Before == 0 || observation.MessageId < expected.Before) ||
                input is UnresolvedCapture unresolved && unresolved.Peer == expected.Peer)
                continue;
            throw new InvalidDataException("A Telegram history entry does not belong to its requested page.");
        }
    }
}
