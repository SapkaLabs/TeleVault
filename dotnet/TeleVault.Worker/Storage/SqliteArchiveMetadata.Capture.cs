using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    public LiveResume ReadLiveResume(AccountArchive scope)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var command = CreateScopedCommand(reader, scope, """
            SELECT receipt, position, protected_peers, connection = 2 FROM capture_live
            WHERE workspace_id = $workspace AND account_id = $account
            """);
        using var row = command.ExecuteReader();
        return row.Read()
            ? new LiveResume(row.GetInt64(0), ReadBytes(row, 1), ReadBytes(row, 2), row.GetBoolean(3))
            : new LiveResume(0, [], []);
    }

    internal (string Connection, bool KnownGap)? ReadTelegramCaptureHealth(AccountArchive scope)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var command = CreateScopedCommand(reader, scope, """
            SELECT live.connection, EXISTS (SELECT 1 FROM capture_coverage AS coverage
                WHERE coverage.workspace_id = live.workspace_id AND coverage.account_id = live.account_id AND coverage.reason IN (2, 3))
            FROM capture_live AS live
            WHERE live.workspace_id = $workspace AND live.account_id = $account
                AND EXISTS (SELECT 1 FROM live_capture_interest AS selected WHERE selected.workspace_id = live.workspace_id
                    AND selected.account_id = live.account_id)
            """);
        using var row = command.ExecuteReader();
        return row.Read() ? (row.GetInt32(0) switch
        {
            1 => "connecting", 2 => "receiving", 3 => "interrupted",
            _ => throw new InvalidDataException("Invalid Telegram capture connection state."),
        }, row.GetBoolean(1)) : null;
    }

    public CaptureCommit CommitLive(LiveCaptureBatch batch)
    {
        batch.Validate();
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var scope = batch.Authority.Scope;
            var write = new CaptureWriter(transaction, scope);
            long receipt = batch.PreviousReceipt + 1;
            byte[] delivery = batch.Delivery.ToByteArray();
            if (!write.HasAuthority(batch.Authority))
                return CaptureCommit.Fenced;

            using (var command = write.Command("""
                SELECT live_receipt FROM capture_batch
                WHERE workspace_id = $workspace AND account_id = $account AND delivery = $delivery
                """, ("$delivery", delivery)))
            {
                object? existing = command.ExecuteScalar();
                if (existing is not null)
                    return existing is long saved && saved == receipt
                        ? CaptureCommit.AlreadyCommitted : CaptureCommit.ConflictingDelivery;
            }

            using (var command = write.Command("""
                SELECT receipt FROM capture_live WHERE workspace_id = $workspace AND account_id = $account
                """))
            {
                if ((command.ExecuteScalar() as long? ?? 0) != batch.PreviousReceipt)
                    return CaptureCommit.Fenced;
            }

            long observed = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long batchId = write.BeginBatch(batch.Authority, delivery, receipt, observed);
            bool changed = false;
            bool ambiguous = false;
            for (int ordinal = 0; ordinal < batch.Inputs.Length; ordinal++)
            {
                var outcome = write.RecordInput(batchId, ordinal, batch.Inputs[ordinal]);
                changed |= outcome == InputOutcome.Captured;
                ambiguous |= outcome == InputOutcome.Unresolved;
            }

            CaptureCoverage? coverage = batch.Coverage ?? (ambiguous ? CaptureCoverage.Ambiguous : null);
            if (coverage is { } observedCoverage)
                write.RecordCoverage(batchId, observed, observedCoverage);

            using (var command = write.Command("""
                SELECT connection = 2 FROM capture_live WHERE workspace_id = $workspace AND account_id = $account
                """))
            {
                bool wasReceiving = command.ExecuteScalar() is 1L;
                write.SaveResume(receipt, observed, batch.Checkpoint);
                if (changed || ambiguous || coverage is not null || !wasReceiving)
                    AppendNotification(transaction, scope, ArchiveResource.Archive);
            }

            transaction.Commit();
            return CaptureCommit.Committed;
        }
    }

    internal bool TryApplyTelegramPolicy(LiveCaptureAuthority authority)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, authority.Scope);
            if (!writer.HasAuthority(authority))
                return false;

            using var command = writer.Command("""
                UPDATE capture_policy SET applied_revision = $revision WHERE workspace_id = $workspace AND account_id = $account
                    AND desired_revision = $revision AND applied_revision <> $revision
                """, ("$revision", authority.PolicyRevision));
            if (command.ExecuteNonQuery() != 0)
                AppendNotification(transaction, authority.Scope, ArchiveResource.Account);
            transaction.Commit();
            return true;
        }
    }

    internal void MarkTelegramCaptureInterrupted(LiveCaptureAuthority authority)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, authority.Scope);
            if (!writer.HasAuthority(authority))
                return;
            using var command = writer.Command("""
                INSERT INTO capture_live (workspace_id, account_id, connection) VALUES ($workspace, $account, 3)
                ON CONFLICT (workspace_id, account_id) DO UPDATE SET connection = 3 WHERE capture_live.connection <> 3
                """);
            if (command.ExecuteNonQuery() != 0)
            {
                writer.RecordCoverage(null, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), CaptureCoverage.Interrupted);
                AppendNotification(transaction, authority.Scope, ArchiveResource.Archive);
            }
            transaction.Commit();
        }
    }

    internal void ScheduleTelegramReconciliation(LiveCaptureAuthority authority)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var writer = new CaptureWriter(transaction, authority.Scope);
            if (!writer.HasAuthority(authority))
                return;
            if (writer.EnqueueReconciliation(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                AppendNotification(transaction, authority.Scope, ArchiveResource.Work);
            transaction.Commit();
        }
    }

    private static ImmutableArray<byte> ReadBytes(SqliteDataReader row, int ordinal) =>
        ImmutableArray.Create(row.GetFieldValue<byte[]>(ordinal));

    private static SqliteCommand CreateScopedCommand(SqliteConnection connection, AccountArchive scope, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
        command.Parameters.AddWithValue("$account", scope.AccountId);
        return command;
    }

    private sealed class CaptureWriter(SqliteTransaction transaction, AccountArchive scope)
    {
        internal SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
        {
            var command = CreateScopedCommand(transaction.Connection!, scope, sql);
            command.Transaction = transaction;
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return command;
        }

        private void Execute(string sql, params (string Name, object? Value)[] parameters)
        {
            using var command = Command(sql, parameters);
            command.ExecuteNonQuery();
        }

        private long? ReadInt64(string sql, params (string Name, object? Value)[] parameters)
        {
            using var command = Command(sql, parameters);
            return command.ExecuteScalar() as long?;
        }

        internal bool HasAuthority(LiveCaptureAuthority authority) =>
            ReadInt64("""
                SELECT 1 FROM work_account
                WHERE workspace_id = $workspace AND account_id = $account
                    AND generation = $generation AND policy_revision = $policy AND control_revision = $control
                    AND source_enabled AND NOT paused
                """, ("$generation", authority.Generation), ("$policy", authority.PolicyRevision),
                    ("$control", authority.ControlRevision)) == 1;

        internal long BeginBatch(LiveCaptureAuthority authority, byte[] delivery, long? receipt, long observed, int origin = 1) =>
            ReadInt64("""
                INSERT INTO capture_batch
                    (workspace_id, account_id, origin, generation, policy_revision, observed_at, delivery, live_receipt)
                VALUES ($workspace, $account, $origin, $generation, $policy, $observed, $delivery, $receipt)
                RETURNING id
                """, ("$generation", authority.Generation), ("$policy", authority.PolicyRevision),
                    ("$observed", observed), ("$delivery", delivery), ("$receipt", receipt), ("$origin", origin))!.Value;

        internal InputOutcome RecordInput(long batch, int ordinal, CaptureInput input, bool history = false)
        {
            var (peer, messageId) = input switch
            {
                MessageObservation observation => (observation.Peer, (int?)observation.MessageId),
                UnresolvedCapture unresolved => (unresolved.Peer, unresolved.MessageId),
                _ => (null, null),
            };
            long? chat = peer is null ? null : ReadInt64("""
                SELECT source.chat_id FROM chat_source AS source
                JOIN live_capture_interest AS selected USING (workspace_id, account_id, chat_id)
                JOIN chats AS chat ON chat.workspace_id = source.workspace_id AND chat.account_id = source.account_id
                    AND chat.id = source.chat_id
                WHERE source.workspace_id = $workspace AND source.account_id = $account
                    AND source.peer_kind = $kind AND source.peer_id = $peer AND chat.selected
                """, ("$kind", (int)peer.Kind), ("$peer", peer.Id));

            InputOutcome outcome = input switch
            {
                OutsideMessageArchive => InputOutcome.OutsideMessageArchive,
                UnresolvedCapture when peer is null || chat is not null => InputOutcome.Unresolved,
                MessageObservation when chat is not null => InputOutcome.Captured,
                _ => InputOutcome.OutsidePolicy,
            };
            bool keepIdentity = outcome != InputOutcome.OutsidePolicy;
            Execute("""
                INSERT INTO capture_input
                    (workspace_id, account_id, batch_id, ordinal, outcome, peer_kind, peer_id, message_id, unresolved)
                VALUES ($workspace, $account, $batch, $ordinal, $outcome, $kind, $peer, $message, $unresolved)
                """, ("$batch", batch), ("$ordinal", ordinal), ("$outcome", (int)outcome),
                    ("$kind", keepIdentity ? (int?)peer?.Kind : null), ("$peer", keepIdentity ? peer?.Id : null),
                    ("$message", keepIdentity ? messageId : null),
                    ("$unresolved", outcome == InputOutcome.Unresolved && input is UnresolvedCapture unresolvedInput
                        ? unresolvedInput.ProtectedEvidence.ToArray() : null));

            return input is MessageObservation message && chat is { } chatId
                ? RecordObservation(batch, ordinal, chatId, message, history)
                : outcome;
        }

        private InputOutcome RecordObservation(long batch, int ordinal, long chat, MessageObservation message, bool history)
        {
            byte[] identity = message.SourceIdentity.ToArray();
            var transition = message.Transition;
            long? repeated = history ? ReadInt64("""
                SELECT id FROM captured_observation
                WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat
                    AND message_id = $message AND source_identity = $identity
                ORDER BY id LIMIT 1
                """, ("$chat", chat), ("$message", message.MessageId), ("$identity", identity)) : transition is null ? null : ReadInt64("""
                SELECT id FROM captured_observation
                WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat
                    AND message_id = $message AND stream_kind = $kind AND stream_id = $stream
                    AND pts = $pts AND source_identity = $identity
                ORDER BY id LIMIT 1
                """, ("$chat", chat), ("$message", message.MessageId), ("$kind", transition.Kind),
                    ("$stream", transition.ChannelId), ("$pts", transition.Pts), ("$identity", identity));

            if (repeated is { } existing)
            {
                Execute("""
                    UPDATE capture_input SET outcome = 5
                    WHERE workspace_id = $workspace AND account_id = $account AND batch_id = $batch AND ordinal = $ordinal;
                    INSERT INTO capture_replay
                        (workspace_id, account_id, batch_id, ordinal, chat_id, message_id, observation_id)
                    VALUES ($workspace, $account, $batch, $ordinal, $chat, $message, $original);
                    """, ("$batch", batch), ("$ordinal", ordinal), ("$chat", chat),
                        ("$message", message.MessageId), ("$original", existing));
                return InputOutcome.Repeated;
            }

            var current = ReadCurrent(chat, message.MessageId);
            bool deleted = message.State is DeletedMessage;
            Projection projection = history && current is { Deleted: true }
                ? Projection.Historical : ChooseProjection(current, transition, deleted);
            var present = message.State as PresentMessage;
            long observation = ReadInt64("""
                INSERT INTO captured_observation (workspace_id, account_id, chat_id, message_id, batch_id, ordinal,
                    disposition, deleted, body, sent_at, edited_at, sender_kind, sender_id, sender_display,
                    stream_kind, stream_id, pts, source_identity, outgoing, reply_to)
                VALUES ($workspace, $account, $chat, $message, $batch, $ordinal,
                    $projection, $deleted, $body, $sent, $edited, $senderKind, $sender, $display,
                    $kind, $stream, $pts, $identity, $outgoing, $reply)
                RETURNING id
                """, ("$chat", chat), ("$message", message.MessageId), ("$batch", batch), ("$ordinal", ordinal),
                    ("$projection", (int)projection), ("$deleted", deleted), ("$body", present?.Body),
                    ("$sent", present?.SentAt), ("$edited", present?.EditedAt), ("$senderKind", (int?)present?.Sender?.Kind),
                    ("$sender", present?.Sender?.Id), ("$display", present?.SenderDisplay), ("$kind", transition?.Kind),
                    ("$stream", transition?.ChannelId), ("$pts", transition?.Pts), ("$identity", identity),
                    ("$outgoing", present?.Outgoing), ("$reply", present?.ReplyTo))!.Value;

            if (projection == Projection.Current)
            {
                Execute("""
                    INSERT INTO current_message (workspace_id, account_id, chat_id, message_id, observation_id)
                    VALUES ($workspace, $account, $chat, $message, $observation)
                    ON CONFLICT (workspace_id, account_id, chat_id, message_id)
                    DO UPDATE SET observation_id = excluded.observation_id
                    """, ("$chat", chat), ("$message", message.MessageId), ("$observation", observation));
            }

            if (present is not null)
            {
                for (int index = 0; index < present.Media.Length; index++)
                    RecordMedia(chat, observation, index, present.Media[index]);
            }

            return projection == Projection.Unresolved ? InputOutcome.Unresolved : InputOutcome.Captured;
        }

        private CurrentObservation? ReadCurrent(long chat, int message)
        {
            using var command = Command("""
                SELECT observation.stream_id, observation.pts, observation.deleted
                FROM current_message AS current JOIN captured_observation AS observation ON current.observation_id = observation.id
                WHERE current.workspace_id = $workspace AND current.account_id = $account
                    AND current.chat_id = $chat AND current.message_id = $message
                """, ("$chat", chat), ("$message", message));
            using var row = command.ExecuteReader();
            return row.Read()
                ? new(row.IsDBNull(0) ? null : new SourceTransition(row.GetInt64(0), row.GetInt32(1)), row.GetBoolean(2))
                : null;
        }

        private static Projection ChooseProjection(CurrentObservation? current, SourceTransition? incoming, bool deleted)
        {
            if (current is null)
                return Projection.Current;

            if (current.Transition is { } previous && incoming is not null && previous.ChannelId == incoming.ChannelId)
            {
                if (incoming.Pts < previous.Pts)
                    return Projection.Historical;
                if (incoming.Pts == previous.Pts || current.Deleted && !deleted)
                    return Projection.Unresolved;
                return Projection.Current;
            }

            return current.Transition is null && incoming is not null && (!current.Deleted || deleted)
                ? Projection.Current : Projection.Unresolved;
        }

        private void RecordMedia(long chat, long observation, int ordinal, CapturedMedia media)
        {
            long id = ReadInt64("""
                INSERT INTO captured_media
                    (observation_id, ordinal, kind, source_id, mime, filename, size, protected_locator, protected_metadata)
                VALUES ($observation, $ordinal, $kind, $source, $mime, $filename, $size, $locator, $metadata)
                RETURNING id
                """, ("$observation", observation), ("$ordinal", ordinal), ("$kind", (int)media.Kind),
                    ("$source", media.SourceId), ("$mime", media.Mime), ("$filename", media.FileName),
                    ("$size", media.Length), ("$locator", Blob(media.ProtectedLocator)),
                    ("$metadata", Blob(media.ProtectedMetadata)))!.Value;
            if (!media.ProtectedLocator.IsDefaultOrEmpty)
                Enqueue(chat, WorkKind.Media, "media:" + id.ToString(CultureInfo.InvariantCulture));
        }

        internal void RecordCoverage(long? batch, long observed, CaptureCoverage coverage)
        {
            Execute("""
                INSERT INTO capture_coverage (workspace_id, account_id, reason, observed_at, batch_id)
                VALUES ($workspace, $account, $reason, $observed, $batch)
                """, ("$reason", (int)coverage), ("$observed", observed), ("$batch", batch));
            if (coverage != CaptureCoverage.Unverified)
                EnqueueReconciliation(observed);
        }

        internal bool EnqueueReconciliation(long observed)
        {
            var chats = new List<long>();
            using (var command = Command("""
                SELECT selected.chat_id FROM live_capture_interest AS selected
                WHERE selected.workspace_id = $workspace AND selected.account_id = $account
                    AND NOT EXISTS (
                        SELECT 1 FROM work_chat AS bound JOIN archive_jobs AS job ON job.id = bound.job_id
                        WHERE bound.workspace_id = selected.workspace_id AND bound.account_id = selected.account_id
                            AND bound.chat_id = selected.chat_id AND job.kind = 2 AND job.status BETWEEN 1 AND 5
                    )
                """))
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                    chats.Add(rows.GetInt64(0));
            }

            bool changed = false;
            foreach (long chat in chats)
                changed |= Enqueue(chat, WorkKind.Reconciliation, FormattableString.Invariant($"chat:{chat}:interval:{observed / 300}"));
            return changed;
        }

        internal bool Enqueue(long chat, WorkKind kind, string target)
        {
            using var command = Command("""
                INSERT INTO archive_jobs (workspace_id, account_id, kind, target, parameters_version)
                VALUES ($workspace, $account, $kind, $target, 1)
                ON CONFLICT (workspace_id, account_id, kind, target, parameters_version) DO NOTHING
                RETURNING id
                """, ("$chat", chat), ("$kind", (int)kind), ("$target", target));
            bool created = command.ExecuteScalar() is long;
            command.CommandText = """
                INSERT INTO work_chat (job_id, workspace_id, account_id, chat_id)
                SELECT id, $workspace, $account, $chat FROM archive_jobs
                WHERE workspace_id = $workspace AND account_id = $account
                    AND kind = $kind AND target = $target AND parameters_version = 1
                ON CONFLICT (job_id) DO NOTHING;
                """;
            command.ExecuteNonQuery();
            return created;
        }

        internal void SaveResume(long receipt, long observed, EligibleCheckpoint? checkpoint)
        {
            Execute("""
                INSERT INTO capture_live (workspace_id, account_id, receipt, position, protected_peers, connection, last_observed_at)
                VALUES ($workspace, $account, $receipt, COALESCE($position, X''), COALESCE($peers, X''), 2, $observed)
                ON CONFLICT (workspace_id, account_id) DO UPDATE
                SET receipt = excluded.receipt, position = COALESCE($position, capture_live.position),
                    protected_peers = COALESCE($peers, capture_live.protected_peers),
                    connection = excluded.connection, last_observed_at = excluded.last_observed_at
                """, ("$receipt", receipt), ("$position", checkpoint?.Position.ToArray()),
                    ("$peers", checkpoint?.ProtectedPeers.ToArray()), ("$observed", observed));
        }

        private static byte[]? Blob(ImmutableArray<byte> bytes) =>
            bytes.IsDefaultOrEmpty ? null : bytes.ToArray();

        private sealed record CurrentObservation(SourceTransition? Transition, bool Deleted);
        private enum Projection { Current = 1, Historical = 2, Unresolved = 4 }
    }

    private enum WorkKind { Reconciliation = 2, Media = 3, Backfill = 4 }
    private enum InputOutcome { Captured = 1, OutsidePolicy = 2, OutsideMessageArchive = 3, Unresolved = 4, Repeated = 5 }
}
