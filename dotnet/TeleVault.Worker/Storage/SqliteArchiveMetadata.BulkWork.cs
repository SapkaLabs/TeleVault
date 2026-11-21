using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    private const int BulkClaimSeconds = 30;
    private static readonly TimeSpan BulkClaimLifetime = TimeSpan.FromSeconds(BulkClaimSeconds);
    private static readonly int[] BulkRetryDelays = [1, 5, 30, 120];
    private readonly string _bulkEpoch = Guid.NewGuid().ToString("N");
    private readonly Dictionary<AccountArchive, (long Attempt, long Renewed)> _bulkClaims = [];

    private long StartBulkClaim(CaptureWriter writer, LiveCaptureAuthority authority, long job)
    {
        using var command = writer.Command("""
            INSERT INTO work_attempt (job_id, process_epoch, generation, policy_revision, episode, expires_at)
            SELECT id, $epoch, $generation, $policy, episode, $expires FROM archive_jobs WHERE id = $job
            RETURNING id
            """, ("$job", job), ("$epoch", _bulkEpoch), ("$generation", authority.Generation),
            ("$policy", authority.PolicyRevision), ("$expires", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + BulkClaimSeconds));
        long attempt = (long)command.ExecuteScalar()!;
        command.Parameters.AddWithValue("$attempt", attempt);
        command.CommandText = "UPDATE archive_jobs SET status = 2, current_attempt = $attempt, wait_reason = NULL WHERE id = $job";
        command.ExecuteNonQuery();
        return attempt;
    }

    private void RememberBulkClaim(AccountArchive scope, long attempt) =>
        _bulkClaims[scope] = (attempt, Stopwatch.GetTimestamp());

    private bool HasLiveBulkClaim(AccountArchive scope, long attempt) =>
        _bulkClaims.TryGetValue(scope, out var claim) && claim.Attempt == attempt &&
        Stopwatch.GetElapsedTime(claim.Renewed) < BulkClaimLifetime;

    internal void RecoverBulkWork(AccountArchive scope)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, scope);
            RecoverInterruptedBulkClaims(transaction, writer, scope, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            transaction.Commit();
        }
    }

    internal void SuspendBulkWork(AccountArchive scope)
    {
        lock (_writes)
        {
            if (!_bulkClaims.Remove(scope))
                return;
            using var transaction = _writer.BeginTransaction(deferred: false);
            RequeueTelegramWork(transaction, scope);
            transaction.Commit();
        }
    }

    internal async Task RenewBulkClaimUntilAsync(LiveCaptureAuthority authority, long job, long attempt, CancellationToken completed)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(completed))
            {
                lock (_writes)
                {
                    if (!HasLiveBulkClaim(authority.Scope, attempt))
                        return;
                    using var transaction = _writer.BeginTransaction(deferred: false);
                    var writer = new CaptureWriter(transaction, authority.Scope);
                    if (!writer.HasAuthority(authority))
                        return;
                    using var renew = writer.Command("""
                        UPDATE work_attempt SET expires_at = $expires
                        WHERE id = $attempt AND job_id = $job AND process_epoch = $epoch AND result IS NULL
                            AND EXISTS (SELECT 1 FROM archive_jobs WHERE id = $job AND status = 2 AND current_attempt = $attempt)
                        """, ("$attempt", attempt), ("$job", job), ("$epoch", _bulkEpoch),
                        ("$expires", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + BulkClaimSeconds));
                    if (renew.ExecuteNonQuery() != 1)
                        return;
                    transaction.Commit();
                    RememberBulkClaim(authority.Scope, attempt);
                }
            }
        }
        catch (OperationCanceledException) when (completed.IsCancellationRequested)
        {
        }
    }

    private void RecoverInterruptedBulkClaims(SqliteTransaction transaction, CaptureWriter writer, AccountArchive scope, long now)
    {
        long liveAttempt = _bulkClaims.TryGetValue(scope, out var claim) && HasLiveBulkClaim(scope, claim.Attempt) ? claim.Attempt : 0;
        using var read = writer.Command("""
            SELECT job.id, attempt.id, job.failures
            FROM archive_jobs AS job JOIN work_attempt AS attempt ON attempt.id = job.current_attempt
            WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind IN (2, 3, 4)
                AND job.status = 2 AND attempt.result IS NULL AND (attempt.process_epoch <> $epoch OR attempt.id <> $live)
            LIMIT 100
            """, ("$epoch", _bulkEpoch), ("$live", liveAttempt));
        var interrupted = new List<(long Job, long Attempt, int Failures)>();
        using (var rows = read.ExecuteReader())
            while (rows.Read())
                interrupted.Add((rows.GetInt64(0), rows.GetInt64(1), rows.GetInt32(2)));

        foreach (var job in interrupted)
        {
            bool attention = job.Failures >= BulkRetryDelays.Length;
            using var recover = writer.Command("""
                UPDATE retained_original SET reserved = 0 WHERE job_id = $job;
                UPDATE work_attempt SET result = 9 WHERE id = $attempt;
                UPDATE archive_jobs SET status = $status, failures = min(failures + 1, 5),
                    current_attempt = NULL, eligible_at = $eligible WHERE id = $job;
                """, ("$job", job.Job), ("$attempt", job.Attempt), ("$status", attention ? 5 : 3),
                ("$eligible", attention ? 0 : BulkRetryAt(now, job.Failures)));
            recover.ExecuteNonQuery();
        }

        if (interrupted.Count > 0)
            AppendNotification(transaction, scope, ArchiveResource.Work);
    }

    private static long BulkRetryAt(long now, int failures)
    {
        int delay = BulkRetryDelays[failures];
        return now + delay + Random.Shared.Next(delay / 5 + 1);
    }
}
