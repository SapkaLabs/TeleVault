using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    private const int TimelinePageSize = 48;
    private const int HistoryPageSize = 32;
    private const int SharedMediaPageSize = 24;

    internal ReaderTimeline ReadReaderTimeline(AccountArchive scope, long chat, ReaderTimelineQuery query)
    {
        if ((query.Page == ReaderTimelinePage.Latest) != (query.Anchor is null))
            throw new ArgumentException("Invalid conversation page.");

        return ReadReaderPage(snapshot =>
        {
            var summary = RequireReaderChat(snapshot, scope, chat);
            var migration = ReadReaderMigration(snapshot, scope, chat);
            var route = new ReaderConversation(scope, chat, migration);
            var boundary = query.Anchor is { } anchor ? route.Key(anchor) : null;
            var rows = query.Page switch
            {
                ReaderTimelinePage.Latest or ReaderTimelinePage.Before =>
                    ReadConversationRows(snapshot, route, TimelineRelation.Older, boundary, TimelinePageSize),
                ReaderTimelinePage.After => ReadConversationRows(snapshot, route, TimelineRelation.Newer, boundary, TimelinePageSize),
                ReaderTimelinePage.Around => ReadAroundAnchor(snapshot, route, boundary!),
                _ => throw new ArgumentException("Invalid conversation page."),
            };

            var newest = ReadConversationRows(snapshot, route, TimelineRelation.Older, null, 1).SingleOrDefault()?.Anchor;
            bool older = rows.Count > 0 &&
                ReadConversationRows(snapshot, route, TimelineRelation.Older, route.Key(rows[0].Anchor), 1).Count > 0;
            bool newer = rows.Count > 0 && rows[^1].Anchor != newest;
            for (int index = 0; index < rows.Count; index++)
                rows[index] = rows[index] with { Media = ReadReaderMedia(snapshot, scope, rows[index].Observation) };

            return new ReaderTimeline(scope.AccountId, chat, summary, rows, older, newer, newest, migration);
        });
    }

    internal ReaderHistory ReadReaderHistory(AccountArchive scope, ReaderAnchor anchor, long? after) =>
        ReadReaderObservations(scope, anchor, after, retained: false, observation: null);

    internal ReaderHistory ReadRetainedObservation(AccountArchive scope, ReaderAnchor anchor, long? observation) =>
        ReadReaderObservations(scope, anchor, after: null, retained: true, observation);

    private ReaderHistory ReadReaderObservations(AccountArchive scope, ReaderAnchor anchor, long? after, bool retained, long? observation)
    {
        if (anchor.Message <= 0 || after is 0 or long.MinValue || observation == 0)
            throw new ArgumentException("Invalid message history position.");
        return ReadReaderPage(snapshot =>
        {
            RequireReaderChat(snapshot, scope, anchor.Chat);
            if (retained && observation is null)
            {
                using var saved = ReaderCommand(snapshot, """
                    SELECT observation FROM reader_index_source
                    WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat AND message_id = $message
                        AND deleted AND body IS NOT NULL
                    """, ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", anchor.Chat), ("$message", anchor.Message));
                if (saved.ExecuteScalar() is not long selected)
                    return new ReaderHistory(scope.AccountId, anchor, [], null);
                observation = selected;
            }

            using var command = ReaderCommand(snapshot, """
                WITH observations AS (
                    SELECT observation.id, observation.body, observation.sent_at, observation.edited_at,
                        batch.observed_at, observation.sender_display, batch.origin, observation.disposition, observation.deleted,
                        1 AS segment, observation.id AS position
                    FROM captured_observation AS observation JOIN capture_batch AS batch ON batch.id = observation.batch_id
                    WHERE observation.workspace_id = $workspace AND observation.account_id = $account AND observation.chat_id = $chat
                        AND observation.message_id = $message
                    UNION ALL
                    SELECT -id, body, NULL, NULL, NULL, NULL, 0, 1, 0, 0, id
                    FROM message_observations WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat
                        AND message_id = $message
                )
                SELECT id, body, sent_at, edited_at, observed_at, sender_display, origin, disposition, deleted
                FROM observations WHERE ($segment IS NULL OR (segment, position) > ($segment, $position))
                    AND ($observation IS NULL OR (id = $observation AND disposition = 1 AND NOT deleted))
                ORDER BY segment, position LIMIT $limit
                """, ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", anchor.Chat),
                ("$message", anchor.Message), ("$segment", after.HasValue ? after.Value > 0 ? 1 : 0 : null),
                ("$position", after.HasValue ? Math.Abs(after.Value) : null), ("$observation", observation), ("$limit", HistoryPageSize + 1));
            var rows = ReadRows(command, ReadRevision);
            if (rows.Count == 0 && after is null)
                throw new KeyNotFoundException("The captured message was not found.");
            long? next = rows.Count > HistoryPageSize ? rows[HistoryPageSize - 1].Id : null;
            if (next.HasValue)
                rows.RemoveAt(HistoryPageSize);
            for (int index = 0; index < rows.Count; index++)
                rows[index] = rows[index] with { Media = ReadReaderMedia(snapshot, scope, rows[index].Id) };
            return new ReaderHistory(scope.AccountId, anchor, rows, next);
        });
    }

    internal ReaderSharedMedia ReadSharedMedia(AccountArchive scope, long chat, long? after)
    {
        if (after is <= 0)
            throw new ArgumentException("Invalid shared media cursor.");
        return ReadReaderPage(snapshot =>
        {
            RequireReaderChat(snapshot, scope, chat);
            long? related = ReadReaderMigration(snapshot, scope, chat)?.RelatedChat(chat);
            using var command = ReaderCommand(snapshot, """
                SELECT current.chat_id, current.message_id, current.observation
                FROM reader_current AS current
                WHERE current.workspace_id = $workspace AND current.account_id = $account AND current.chat_id IN ($chat, $related)
                    AND ($after IS NULL OR current.observation < $after)
                    AND EXISTS (SELECT 1 FROM captured_media AS media WHERE media.observation_id = current.observation)
                ORDER BY current.observation DESC LIMIT $limit
                """, ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", chat), ("$related", related),
                ("$after", after), ("$limit", SharedMediaPageSize + 1));
            var groups = ReadRows(command, row => new ReaderMediaGroup(new ReaderAnchor(row.GetInt64(0), row.GetInt64(1)), row.GetInt64(2), []));
            long? next = groups.Count > SharedMediaPageSize ? groups[SharedMediaPageSize - 1].Observation : null;
            if (next.HasValue)
                groups.RemoveAt(SharedMediaPageSize);
            for (int index = 0; index < groups.Count; index++)
                groups[index] = groups[index] with { Media = ReadReaderMedia(snapshot, scope, groups[index].Observation) };
            return new ReaderSharedMedia(groups, next);
        });
    }

    private static List<ReaderMessage> ReadAroundAnchor(SqliteTransaction snapshot, ReaderConversation route, TimelineKey key)
    {
        var rows = ReadConversationRows(snapshot, route, TimelineRelation.Older, key, TimelinePageSize / 2);
        var exact = ReadConversationRows(snapshot, route, TimelineRelation.Exact, key, 1).SingleOrDefault()
            ?? throw new KeyNotFoundException("The anchored message was not found.");
        rows.Add(exact);
        rows.AddRange(ReadConversationRows(snapshot, route, TimelineRelation.Newer, key, TimelinePageSize / 2 - 1));
        return rows;
    }

    private static List<ReaderMessage> ReadConversationRows(SqliteTransaction snapshot, ReaderConversation route, TimelineRelation direction,
        TimelineKey? key, int limit)
    {
        var (relation, order) = direction switch
        {
            TimelineRelation.Older => ("<", "DESC"),
            TimelineRelation.Newer => (">", "ASC"),
            TimelineRelation.Exact => ("=", "ASC"),
            _ => throw new ArgumentOutOfRangeException(nameof(direction)),
        };
        using var command = ReaderCommand(snapshot, $"""
            WITH conversation AS (
                SELECT current.*, CASE WHEN chat_id = $predecessor THEN 0 ELSE 1 END AS segment,
                    CASE WHEN observation > 0 THEN (SELECT count(*) FROM captured_observation AS revision
                      WHERE revision.workspace_id = current.workspace_id AND revision.account_id = current.account_id
                        AND revision.chat_id = current.chat_id AND revision.message_id = current.message_id)
                    ELSE (SELECT count(*) FROM message_observations AS revision
                      WHERE revision.workspace_id = current.workspace_id AND revision.account_id = current.account_id
                        AND revision.chat_id = current.chat_id AND revision.message_id = current.message_id) END AS versions
                FROM reader_current AS current
                WHERE workspace_id = $workspace AND account_id = $account AND chat_id IN ($chat, $related)
            )
            SELECT chat_id, message_id, observation, body, sent_at, edited_at, observed_at, sender_display, outgoing, reply_to, deleted, versions
            FROM conversation WHERE $segment IS NULL OR (segment, message_id) {relation} ($segment, $message)
            ORDER BY segment {order}, message_id {order} LIMIT $limit
            """, ("$workspace", route.Scope.WorkspaceId), ("$account", route.Scope.AccountId), ("$chat", route.Chat),
            ("$related", route.Other), ("$predecessor", route.Predecessor), ("$segment", key?.Segment), ("$message", key?.Message), ("$limit", limit));
        var rows = ReadRows(command, row => new ReaderMessage(new ReaderAnchor(row.GetInt64(0), row.GetInt64(1)), row.GetInt64(2),
            ReaderText(row, 3), ReaderNumber(row, 4), ReaderNumber(row, 5), ReaderNumber(row, 6), ReaderText(row, 7),
            row.IsDBNull(8) ? null : row.GetBoolean(8), ReaderNumber(row, 9), row.GetBoolean(10), row.GetInt64(11), []));
        if (direction == TimelineRelation.Older)
            rows.Reverse();
        return rows;
    }

    private static ReaderRevision ReadRevision(SqliteDataReader row)
    {
        var provenance = (ReaderProvenance)row.GetInt32(6);
        if (!Enum.IsDefined(provenance))
            throw new InvalidDataException("The captured revision has an invalid source.");
        var resolution = row.GetInt32(7) switch
        {
            1 or 3 => ReaderResolution.Confirmed,
            2 => ReaderResolution.Historical,
            4 => ReaderResolution.Unresolved,
            _ => throw new InvalidDataException("The captured revision has an invalid resolution."),
        };
        return new ReaderRevision(row.GetInt64(0), ReaderText(row, 1), ReaderNumber(row, 2), ReaderNumber(row, 3), ReaderNumber(row, 4),
            ReaderText(row, 5), provenance, resolution, row.GetBoolean(8), []);
    }

    private static IReadOnlyList<ReaderMedia> ReadReaderMedia(SqliteTransaction snapshot, AccountArchive scope, long observation)
    {
        if (observation <= 0)
            return [];
        using var command = ReaderCommand(snapshot, """
            SELECT media.id, media.filename, original.safe_type, original.phase, COALESCE(original.damaged, 0),
                job.status, media.protected_locator IS NOT NULL, COALESCE(owner.source_enabled, 0), COALESCE(owner.paused, 0), chat.selected
            FROM captured_media AS media JOIN captured_observation AS observation ON observation.id = media.observation_id
            JOIN chats AS chat ON chat.workspace_id = observation.workspace_id AND chat.account_id = observation.account_id
                AND chat.id = observation.chat_id
            LEFT JOIN retained_original AS original ON original.media_id = media.id
            LEFT JOIN archive_jobs AS job ON job.workspace_id = observation.workspace_id AND job.account_id = observation.account_id
                AND job.kind = 3 AND job.target = 'media:' || media.id
            LEFT JOIN work_account AS owner ON owner.workspace_id = observation.workspace_id AND owner.account_id = observation.account_id
            WHERE media.observation_id = $observation AND observation.workspace_id = $workspace AND observation.account_id = $account
            ORDER BY media.ordinal LIMIT 256
            """, ("$observation", observation), ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId));
        return ReadRows(command, row => new ReaderMedia(row.GetInt64(0), ReaderText(row, 1),
            row.IsDBNull(2) ? null : ((OriginalPreviewType)row.GetInt32(2)).Mime(), ReaderMediaState(row)));
    }

    private static ReaderMediaAvailability ReaderMediaState(SqliteDataReader row)
    {
        var job = row.IsDBNull(5) ? (ArchiveJobStatus?)null : (ArchiveJobStatus)row.GetInt32(5);
        if (row.GetBoolean(4) || job == ArchiveJobStatus.NeedsAttention)
            return ReaderMediaAvailability.Repair;
        if (!row.IsDBNull(3) && row.GetInt32(3) == (int)MediaRecoveryPhase.Available)
            return ReaderMediaAvailability.Available;
        if (!row.GetBoolean(6) || job is ArchiveJobStatus.SourceUnavailable or ArchiveJobStatus.Cancelled)
            return ReaderMediaAvailability.Unavailable;
        if (row.GetBoolean(8) || !row.GetBoolean(9))
            return ReaderMediaAvailability.Paused;
        if (!row.GetBoolean(7) || job is ArchiveJobStatus.RetryScheduled or ArchiveJobStatus.Waiting)
            return ReaderMediaAvailability.Waiting;
        return job == ArchiveJobStatus.Running ? ReaderMediaAvailability.Downloading : ReaderMediaAvailability.Pending;
    }

    private enum TimelineRelation { Older, Newer, Exact }
    private sealed record TimelineKey(int Segment, long Message);

    private sealed record ReaderConversation(AccountArchive Scope, long Chat, ReaderMigration? Migration)
    {
        internal long? Other => Migration?.RelatedChat(Chat);
        internal long Predecessor => Other.HasValue ? Migration!.Predecessor : Chat;

        internal TimelineKey Key(ReaderAnchor value)
        {
            if (value.Message <= 0 || value.Chat != Chat && value.Chat != Other)
                throw new KeyNotFoundException("The anchored message does not belong to the conversation.");
            return new TimelineKey(value.Chat == Predecessor ? 0 : 1, value.Message);
        }
    }
}
