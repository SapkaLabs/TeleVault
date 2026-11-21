using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed record TelegramHistoryClaim(LiveCaptureAuthority Authority, long Job, long Attempt, long ExpiresAt,
    TelegramHistoryRequest Request, bool Backfill);

internal sealed partial class SqliteArchiveMetadata
{
    private readonly string _historyWorkerEpoch = Guid.NewGuid().ToString("N");
    private static readonly int[] HistoryRetryDelays = [1, 5, 30, 120];

    internal TelegramHistoryClaim? TryClaimTelegramHistory(LiveCaptureAuthority authority)
    {
        lock (_writes)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, authority.Scope);
            if (!writer.HasAuthority(authority))
                return null;

            using (var reclaim = writer.Command("""
                UPDATE work_attempt SET result = 9 WHERE id IN (
                    SELECT j.current_attempt FROM archive_jobs AS j JOIN work_attempt AS a ON a.id = j.current_attempt
                    WHERE j.workspace_id = $workspace AND j.account_id = $account AND j.kind IN (2, 4) AND j.status = 2
                        AND a.result IS NULL AND (a.process_epoch <> $epoch OR a.expires_at <= $now)
                );
                UPDATE archive_jobs AS job SET status = 1, current_attempt = NULL
                WHERE workspace_id = $workspace AND account_id = $account AND kind IN (2, 4) AND status = 2
                    AND EXISTS (SELECT 1 FROM work_attempt AS a WHERE a.id = job.current_attempt AND a.result = 9);
                """, ("$epoch", _historyWorkerEpoch), ("$now", now)))
            {
                reclaim.ExecuteNonQuery();
            }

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
                    AND (job.status = 1 OR job.status = 3 AND job.eligible_at <= $now)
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

            long expires = now + 120;
            using var claim = writer.Command("""
                INSERT INTO work_attempt (job_id, process_epoch, generation, policy_revision, episode, expires_at)
                SELECT id, $epoch, $generation, $policy, episode, $expires FROM archive_jobs WHERE id = $job
                RETURNING id
                """, ("$job", job), ("$epoch", _historyWorkerEpoch), ("$generation", authority.Generation),
                ("$policy", authority.PolicyRevision), ("$expires", expires));
            long attempt = (long)claim.ExecuteScalar()!;
            claim.Parameters.AddWithValue("$attempt", attempt);
            claim.CommandText = "UPDATE archive_jobs SET status = 2, current_attempt = $attempt, wait_reason = NULL WHERE id = $job";
            claim.ExecuteNonQuery();
            AppendNotification(transaction, authority.Scope, ArchiveResource.Work);
            transaction.Commit();
            return new TelegramHistoryClaim(authority, job, attempt, expires, request, backfill);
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
            if (!OwnsHistoryClaim(writer, claim, now))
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

    internal void RetryTelegramHistory(TelegramHistoryClaim claim, DateTimeOffset retryAt)
    {
        lock (_writes)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, claim.Authority.Scope);
            if (!OwnsHistoryClaim(writer, claim, now))
                return;
            using var command = writer.Command("SELECT failures FROM archive_jobs WHERE id = $job", ("$job", claim.Job));
            int failures = checked((int)(long)command.ExecuteScalar()!);
            bool attention = failures >= HistoryRetryDelays.Length;
            command.CommandText = """
                UPDATE work_attempt SET result = 3 WHERE id = $attempt;
                UPDATE archive_jobs SET status = $status, current_attempt = NULL, failures = min(failures + 1, 5),
                    eligible_at = $eligible WHERE id = $job;
                """;
            command.Parameters.AddWithValue("$attempt", claim.Attempt);
            command.Parameters.AddWithValue("$status", attention ? 5 : 3);
            command.Parameters.AddWithValue("$eligible", attention ? 0 : Math.Max(retryAt.ToUnixTimeSeconds(), now + HistoryRetryDelays[failures]));
            command.ExecuteNonQuery();
            AppendNotification(transaction, claim.Authority.Scope, ArchiveResource.Work);
            transaction.Commit();
        }
    }

    private bool OwnsHistoryClaim(CaptureWriter writer, TelegramHistoryClaim claim, long now)
    {
        if (claim.ExpiresAt <= now || !writer.HasAuthority(claim.Authority))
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
                AND attempt.result IS NULL AND attempt.expires_at > $now
                AND source.peer_kind = $kind AND source.peer_id = $peer
                AND COALESCE(page.next_before, 0) = $before AND COALESCE(page.upper_bound, 0) = $bound
            """, ("$job", claim.Job), ("$attempt", claim.Attempt), ("$epoch", _historyWorkerEpoch), ("$now", now),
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
