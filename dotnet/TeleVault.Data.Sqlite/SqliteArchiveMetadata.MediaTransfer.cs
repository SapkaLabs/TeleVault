using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    internal const long ArchiveVolumeReserve = ArchiveStorageFacts.VolumeReserve;
    private const long ArchiveVolumeResumeMargin = 128L * 1024 * 1024;

    public ArchiveMediaTransfer? TryClaimMediaTransfer(LiveCaptureAuthority authority, long freeBytes)
    {
        lock (_writes)
        {
            var scope = authority.Scope;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, scope);
            if (!writer.HasAuthority(authority))
                return null;

            RecoverInterruptedBulkClaims(transaction, writer, scope, now);

            MediaCandidate candidate;
            using (var select = writer.Command("""
                SELECT job.id, media.id, source.peer_kind, source.peer_id, observation.message_id,
                    media.kind, media.source_id, media.size, COALESCE(original.refreshed_locator, media.protected_locator),
                    original.object_key, COALESCE(original.phase, 1), COALESCE(original.received, 0), original.manifest,
                    job.wait_reason IN (3, 4), COALESCE(live.protected_peers, X''), COALESCE(original.checked, 0)
                FROM archive_jobs AS job
                JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
                JOIN live_capture_interest AS selected ON selected.workspace_id = bound.workspace_id
                    AND selected.account_id = bound.account_id AND selected.chat_id = bound.chat_id
                JOIN chat_source AS source ON source.workspace_id = bound.workspace_id AND source.account_id = bound.account_id
                    AND source.chat_id = bound.chat_id
                JOIN captured_media AS media ON media.id = CAST(substr(job.target, 7) AS INTEGER) AND job.target = 'media:' || media.id
                JOIN captured_observation AS observation ON observation.id = media.observation_id AND observation.chat_id = bound.chat_id
                    AND observation.workspace_id = job.workspace_id AND observation.account_id = job.account_id
                LEFT JOIN retained_original AS original ON original.job_id = job.id AND original.media_id = media.id
                LEFT JOIN capture_live AS live ON live.workspace_id = job.workspace_id AND live.account_id = job.account_id
                WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.kind = 3
                    AND (job.status = 1 OR job.status = 3 AND job.eligible_at <= $now
                        OR job.status = 4 AND job.wait_reason IN (1, 2, 3, 4, 5) AND job.eligible_at <= $now)
                    AND media.source_id IS NOT NULL AND media.protected_locator IS NOT NULL
                    AND COALESCE(original.damaged, 0) = 0 AND COALESCE(original.phase, 1) < 5
                    AND (SELECT count(*) FROM archive_jobs WHERE status = 2) < 2
                    AND NOT EXISTS (SELECT 1 FROM archive_jobs AS running WHERE running.workspace_id = $workspace
                        AND running.account_id = $account AND running.status = 2)
                ORDER BY job.id LIMIT 1
                """, ("$now", now)))
            using (var row = select.ExecuteReader())
            {
                if (!row.Read())
                {
                    transaction.Commit();
                    return null;
                }
                var peer = new TelegramPeer((TelegramPeerKind)row.GetInt32(2), row.GetInt64(3));
                var source = new TelegramOriginalRequest(peer, row.GetInt32(4), (CapturedMediaKind)row.GetInt32(5), row.GetInt64(6),
                    row.IsDBNull(7) ? null : row.GetInt64(7), ReadBytes(row, 8), ReadBytes(row, 14));
                candidate = new MediaCandidate(row.GetInt64(0), new MediaRevisionId(row.GetInt64(1)), source,
                    row.IsDBNull(9) ? null : new MediaObjectKey(row.GetString(9)), (MediaRecoveryPhase)row.GetInt32(10), row.GetInt64(11),
                    row.IsDBNull(12) ? ImmutableArray.Create(new byte[32]) : ReadBytes(row, 12),
                    !row.IsDBNull(13) && row.GetBoolean(13), row.GetInt64(15));
            }

            using var otherReservations = writer.Command("SELECT COALESCE(sum(reserved), 0) FROM retained_original WHERE job_id <> $job",
                ("$job", candidate.Job));
            long others = (long)otherReservations.ExecuteScalar()!;
            long reserve = candidate.Phase == MediaRecoveryPhase.Receiving
                ? candidate.Source.Length is { } total ? Math.Max(0, total - candidate.Received) : MediaChunk.MaximumLength : 0;
            long margin = ArchiveVolumeReserve + (candidate.StoragePaused ? ArchiveVolumeResumeMargin : 0);
            if (freeBytes < margin || others > freeBytes - margin || reserve > freeBytes - margin - others)
            {
                using var wait = writer.Command("UPDATE archive_jobs SET status = 4, wait_reason = 3, eligible_at = $until WHERE id = $job",
                    ("$job", candidate.Job), ("$until", now + 30));
                wait.ExecuteNonQuery();
                AppendNotification(transaction, scope, ArchiveResource.Work);
                transaction.Commit();
                return null;
            }

            var key = candidate.Key ?? MediaObjectKey.Create();
            using var reserveCommand = writer.Command("""
                INSERT INTO retained_original (media_id, job_id, object_key, manifest, reserved)
                VALUES ($media, $job, $key, zeroblob(32), $reserve)
                ON CONFLICT (media_id) DO UPDATE SET reserved = excluded.reserved
                """, ("$media", candidate.Revision.Value), ("$job", candidate.Job), ("$key", key.Value), ("$reserve", reserve));
            reserveCommand.ExecuteNonQuery();
            long attempt = StartBulkClaim(writer, authority, candidate.Job);
            var nextChunk = ReadVerificationChunk(writer, candidate);
            AppendNotification(transaction, scope, ArchiveResource.Work);
            transaction.Commit();
            RememberBulkClaim(scope, attempt);
            return new ArchiveMediaTransfer(new MediaPublication(scope, candidate.Revision, candidate.Job, attempt, _bulkEpoch,
                authority.Generation, authority.PolicyRevision, authority.ControlRevision), authority, candidate.Phase,
                new MediaTransferProgress(key, candidate.Received, candidate.Digest), candidate.Checked, nextChunk, candidate.Source);
        }
    }

    public RetryArchiveJob RecheckMediaStorage(long workspace, long job, long freeBytes)
    {
        if (workspace <= 0 || job <= 0)
            throw new ArgumentException("Invalid archive media job.");
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            using var command = _writer.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT job.account_id, job.status = 4 AND job.wait_reason IN (3, 4) AND
                    COALESCE(owner.source_enabled AND NOT owner.paused AND chat.selected, 0),
                    captured.size, COALESCE(original.received, 0), COALESCE(original.phase, 1),
                    (SELECT COALESCE(sum(reserved), 0) FROM retained_original WHERE job_id <> $job)
                FROM archive_jobs AS job
                LEFT JOIN work_account AS owner ON owner.workspace_id = job.workspace_id AND owner.account_id = job.account_id
                LEFT JOIN work_chat AS bound ON bound.job_id = job.id AND bound.workspace_id = job.workspace_id AND bound.account_id = job.account_id
                LEFT JOIN chats AS chat ON chat.workspace_id = bound.workspace_id AND chat.account_id = bound.account_id
                    AND chat.id = bound.chat_id
                LEFT JOIN retained_original AS original ON original.job_id = job.id
                LEFT JOIN captured_media AS captured ON captured.id = CAST(substr(job.target, 7) AS INTEGER)
                    AND job.target = 'media:' || captured.id
                WHERE job.workspace_id = $workspace AND job.id = $job AND job.kind = 3
                """;
            command.Parameters.AddWithValue("$workspace", workspace);
            command.Parameters.AddWithValue("$job", job);
            long account;
            using (var row = command.ExecuteReader())
            {
                if (!row.Read())
                    return RetryArchiveJob.Missing;
                if (row.IsDBNull(1) || !row.GetBoolean(1))
                    return RetryArchiveJob.Blocked;
                account = row.GetInt64(0);
                long needed = row.GetInt32(4) == (int)MediaRecoveryPhase.Receiving
                    ? row.IsDBNull(2) ? MediaChunk.MaximumLength : Math.Max(0, row.GetInt64(2) - row.GetInt64(3)) : 0;
                long margin = ArchiveVolumeReserve + ArchiveVolumeResumeMargin;
                long others = row.GetInt64(5);
                if (freeBytes < margin || others > freeBytes - margin || needed > freeBytes - margin - others)
                    return RetryArchiveJob.Blocked;
            }

            command.CommandText = """
                UPDATE archive_jobs SET status = 1, wait_reason = NULL, eligible_at = 0 WHERE workspace_id = $workspace AND id = $job
                """;
            command.ExecuteNonQuery();
            AppendNotification(transaction, workspace, account, ArchiveResource.Work);
            transaction.Commit();
            return RetryArchiveJob.Accepted;
        }
    }

    private static MediaChunk? ReadVerificationChunk(CaptureWriter writer, MediaCandidate candidate)
    {
        if (candidate.Phase is not (MediaRecoveryPhase.VerifyStage or MediaRecoveryPhase.VerifyPublished) ||
            candidate.Checked >= candidate.Received)
            return null;

        using var command = writer.Command("SELECT len, digest FROM retained_chunk WHERE media_id = $media AND offset = $offset",
            ("$media", candidate.Revision.Value), ("$offset", candidate.Checked));
        using var row = command.ExecuteReader();
        if (!row.Read() || row.GetInt32(0) > candidate.Received - candidate.Checked)
            throw new InvalidDataException("The original's verification range is missing or invalid.");
        return new MediaChunk(candidate.Checked, row.GetInt32(0), ReadBytes(row, 1));
    }

    public bool TryCommitMediaChunk(ArchiveMediaTransfer transfer, MediaChunk? chunk, bool complete, ImmutableArray<byte> reference,
        OriginalPreviewType? preview = null)
    {
        if (transfer.Phase != MediaRecoveryPhase.Receiving || !complete && chunk is null || reference.IsDefaultOrEmpty ||
            chunk is not null && chunk.Offset != transfer.Prefix.Length)
            throw new InvalidDataException("Invalid original transfer progress.");
        long length = checked(transfer.Prefix.Length + (chunk?.Length ?? 0));
        if (transfer.Source.Length is { } expected && (length > expected || complete != (length == expected)))
            throw new InvalidDataException("The original transfer stopped at the wrong length.");
        var digest = chunk is null ? transfer.Prefix.Digest : MediaManifest.AppendDigest(transfer.Prefix.Digest, chunk);

        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, transfer.Claim.Scope);
            if (!OwnsTransfer(writer, transfer))
                return false;

            if (chunk is not null)
            {
                using var insert = writer.Command("INSERT INTO retained_chunk (media_id, offset, len, digest) VALUES ($media, $at, $length, $digest)",
                    ("$media", transfer.Claim.Revision.Value), ("$at", chunk.Offset), ("$length", chunk.Length), ("$digest", chunk.Sha256.ToArray()));
                insert.ExecuteNonQuery();
            }
            using var command = writer.Command("""
                UPDATE retained_original SET received = $length, checked = 0, manifest = $digest, reserved = 0,
                    phase = CASE WHEN $complete THEN 2 ELSE 1 END, refreshed_locator = $reference,
                    safe_type = COALESCE(safe_type, $preview) WHERE media_id = $media;
                UPDATE work_attempt SET result = 2 WHERE id = $attempt;
                UPDATE archive_jobs SET status = 1, progress = $length, current_attempt = NULL, failures = 0, eligible_at = 0,
                    episode = episode + 1 WHERE id = $job;
                """, ("$length", length), ("$digest", digest.ToArray()), ("$complete", complete),
                ("$reference", reference.ToArray()), ("$media", transfer.Claim.Revision.Value), ("$preview", (int?)preview),
                ("$attempt", transfer.Claim.AttemptId), ("$job", transfer.Claim.JobId));
            command.ExecuteNonQuery();
            AppendNotification(transaction, transfer.Claim.Scope, ArchiveResource.Work);
            transaction.Commit();
            return true;
        }
    }

    public bool TryCommitMediaVerification(ArchiveMediaTransfer transfer)
    {
        long verified = checked(transfer.Checked + (transfer.VerificationChunk?.Length ?? 0));
        bool complete = verified == transfer.Prefix.Length;
        var phase = transfer.Phase switch
        {
            MediaRecoveryPhase.VerifyStage when complete => MediaRecoveryPhase.Publish,
            MediaRecoveryPhase.Publish => MediaRecoveryPhase.VerifyPublished,
            MediaRecoveryPhase.VerifyPublished when complete => MediaRecoveryPhase.Available,
            MediaRecoveryPhase.VerifyStage or MediaRecoveryPhase.VerifyPublished => transfer.Phase,
            _ => throw new InvalidOperationException("Unexpected original verification phase."),
        };
        if (phase == MediaRecoveryPhase.Available)
            return TryAttachPublishedOriginal(transfer.Claim, transfer.Prefix.Key, transfer.Prefix.Length, transfer.Prefix.Digest,
                expectedChecked: transfer.Checked);

        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, transfer.Claim.Scope);
            if (!OwnsTransfer(writer, transfer))
                return false;
            using var command = writer.Command("""
                UPDATE retained_original SET phase = $phase, checked = $checked WHERE media_id = $media;
                UPDATE work_attempt SET result = 2 WHERE id = $attempt;
                UPDATE archive_jobs SET status = 1, current_attempt = NULL, failures = 0, eligible_at = 0,
                    episode = episode + 1 WHERE id = $job;
                """, ("$media", transfer.Claim.Revision.Value), ("$attempt", transfer.Claim.AttemptId), ("$job", transfer.Claim.JobId),
                ("$phase", (int)phase), ("$checked", transfer.Phase == MediaRecoveryPhase.Publish ? 0 : verified));
            command.ExecuteNonQuery();
            AppendNotification(transaction, transfer.Claim.Scope, ArchiveResource.Work);
            transaction.Commit();
            return true;
        }
    }

    public void DeferMediaTransfer(ArchiveMediaTransfer transfer, ArchiveJobCondition? condition, DateTimeOffset? retryAt = null)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, transfer.Claim.Scope);
            if (!OwnsTransfer(writer, transfer))
                return;

            using var count = writer.Command("SELECT failures FROM archive_jobs WHERE id = $job", ("$job", transfer.Claim.JobId));
            int failures = checked((int)(long)count.ExecuteScalar()!);
            var status = condition switch
            {
                ArchiveJobCondition.HistoricalBytes => ArchiveJobStatus.SourceUnavailable,
                ArchiveJobCondition.IntegrityRepair => ArchiveJobStatus.NeedsAttention,
                { } => ArchiveJobStatus.Waiting,
                _ => failures < BulkRetryDelays.Length ? ArchiveJobStatus.RetryScheduled : ArchiveJobStatus.NeedsAttention,
            };
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long eligible = status switch
            {
                ArchiveJobStatus.RetryScheduled => Math.Max(BulkRetryAt(now, failures), retryAt?.ToUnixTimeSeconds() ?? 0),
                ArchiveJobStatus.Waiting => retryAt?.ToUnixTimeSeconds() ?? now + 30,
                _ => 0,
            };
            using var command = writer.Command("""
                UPDATE retained_original SET reserved = 0 WHERE media_id = $media;
                UPDATE work_attempt SET result = $result WHERE id = $attempt;
                UPDATE archive_jobs SET status = $status, wait_reason = $reason, failures = $failures,
                    eligible_at = $eligible, current_attempt = NULL WHERE id = $job;
                """, ("$media", transfer.Claim.Revision.Value), ("$attempt", transfer.Claim.AttemptId), ("$job", transfer.Claim.JobId),
                ("$status", (int)status), ("$reason", (int?)condition), ("$eligible", eligible),
                ("$failures", condition.HasValue ? failures : Math.Min(failures + 1, 5)),
                ("$result", condition switch { null => 3, ArchiveJobCondition.HistoricalBytes => 5, ArchiveJobCondition.IntegrityRepair => 6, _ => 4 }));
            command.ExecuteNonQuery();
            AppendNotification(transaction, transfer.Claim.Scope, ArchiveResource.Work);
            transaction.Commit();
        }
    }

    private bool OwnsTransfer(CaptureWriter writer, ArchiveMediaTransfer lease)
    {
        if (lease.Claim.ProcessEpoch != _bulkEpoch || !HasLiveBulkClaim(lease.Claim.Scope, lease.Claim.AttemptId) || !writer.HasAuthority(lease.Authority))
            return false;
        var claim = lease.Claim;
        using var command = writer.Command("""
            SELECT 1 FROM archive_jobs AS job JOIN retained_original AS media ON media.job_id = job.id
            JOIN work_attempt AS attempt ON attempt.job_id = job.id AND attempt.id = job.current_attempt
            WHERE job.workspace_id = $workspace AND job.account_id = $account AND job.id = $job AND job.kind = 3 AND job.status = 2
                AND media.media_id = $media AND media.received = $length AND media.manifest = $manifest AND media.phase = $phase
                AND media.object_key = $key AND media.checked = $checked AND NOT media.damaged
                AND attempt.id = $attempt AND attempt.result IS NULL AND attempt.episode = job.episode
                AND attempt.process_epoch = $epoch AND attempt.generation = $generation AND attempt.policy_revision = $policy
            """, ("$job", claim.JobId), ("$media", claim.Revision.Value), ("$length", lease.Prefix.Length),
            ("$manifest", lease.Prefix.Digest.ToArray()), ("$phase", (int)lease.Phase), ("$key", lease.Prefix.Key.Value), ("$checked", lease.Checked),
            ("$attempt", claim.AttemptId), ("$epoch", claim.ProcessEpoch), ("$generation", claim.Generation), ("$policy", claim.PolicyRevision));
        return command.ExecuteScalar() is 1L;
    }

    private sealed record MediaCandidate(long Job, MediaRevisionId Revision, TelegramOriginalRequest Source, MediaObjectKey? Key,
        MediaRecoveryPhase Phase, long Received, ImmutableArray<byte> Digest, bool StoragePaused, long Checked);
}
