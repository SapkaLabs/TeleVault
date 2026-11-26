using Microsoft.Data.Sqlite;
using TeleVault.Data;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveDatabase
{
    private const int ChangePageSize = 24;
    private const int UnseenLimit = 101;
    private const string ChangeQuery = $"""
        WITH changes AS (
            SELECT batch.ObservedAt AS At, observation.Id AS CommitId, 0 AS Ordinal,
                CASE WHEN observation.Deleted THEN 2 ELSE 1 END AS Kind,
                peer.Id AS Chat, message.SourceId AS Message, peer.Name AS ChatName,
                NULL AS Preview,
                observation.Id AS Observation, NULL AS Recording, batch.Origin AS Provenance, NULL AS Source,
                CASE WHEN observation.Deleted THEN (
                    SELECT prior.Id FROM MessageObservationRow AS prior
                    WHERE prior.WorkspaceId = observation.WorkspaceId AND prior.AccountId = observation.AccountId
                        AND prior.MessageId = observation.MessageId AND prior.Id < observation.Id
                        AND prior.Deleted = 0 AND prior.Disposition = 1
                    ORDER BY prior.Id DESC LIMIT 1
                ) ELSE observation.Id END AS PreviewObservation
            FROM CaptureBatch AS batch
            JOIN MessageObservationRow AS observation ON observation.WorkspaceId = batch.WorkspaceId
                AND observation.AccountId = batch.AccountId AND observation.BatchId = batch.Id
            JOIN Message AS message ON message.WorkspaceId = observation.WorkspaceId AND message.AccountId = observation.AccountId
                AND message.Id = observation.MessageId
            JOIN Peer AS peer ON peer.WorkspaceId = message.WorkspaceId AND peer.AccountId = message.AccountId AND peer.Id = message.PeerId
            WHERE batch.WorkspaceId = $workspace AND batch.AccountId = $account AND ($peer IS NULL OR peer.Id = $peer)
                AND ($chatGrantUser IS NULL OR peer.Id IN ({GrantedChatIds}))
                AND ($seen IS NULL OR observation.Id > $seen) AND (observation.Deleted = 1 OR observation.EditedAt IS NOT NULL)
                AND ($since IS NULL OR batch.ObservedAt >= $since) AND ($before IS NULL OR batch.ObservedAt <= $before)
                AND (($kind IN (0,2) AND observation.Deleted = 1) OR
                    ($kind IN (0,1) AND observation.Deleted = 0 AND observation.EditedAt IS NOT NULL))
                AND COALESCE((
                    SELECT resolution.Disposition FROM ObservationResolution AS resolution
                    WHERE resolution.WorkspaceId = observation.WorkspaceId AND resolution.AccountId = observation.AccountId
                        AND resolution.ObservationId = observation.Id
                    ORDER BY resolution.Id DESC LIMIT 1
                ), observation.Disposition) IN (1,2)
            UNION ALL
            SELECT transcript.ObservedAt, transcript.Id, 0, 3, peer.Id, message.SourceId, peer.Name,
                substr(transcript.Body, 1, 160), observation.Id, media.Id, batch.Origin, transcript.Source, NULL
            FROM ArchivedTranscript AS transcript
            JOIN MediaRevision AS media ON media.WorkspaceId = transcript.WorkspaceId AND media.AccountId = transcript.AccountId
                AND media.Id = transcript.MediaId
            JOIN MessageObservationRow AS observation ON observation.WorkspaceId = media.WorkspaceId
                AND observation.AccountId = media.AccountId AND observation.Id = media.ObservationId
            JOIN CaptureBatch AS batch ON batch.WorkspaceId = observation.WorkspaceId AND batch.AccountId = observation.AccountId
                AND batch.Id = observation.BatchId
            JOIN Message AS message ON message.WorkspaceId = observation.WorkspaceId AND message.AccountId = observation.AccountId
                AND message.Id = observation.MessageId
            JOIN Peer AS peer ON peer.WorkspaceId = message.WorkspaceId AND peer.AccountId = message.AccountId AND peer.Id = message.PeerId
            WHERE transcript.WorkspaceId = $workspace AND transcript.AccountId = $account AND transcript.State = 1
                AND ($seen IS NULL OR transcript.Id > $seen)
                AND ($peer IS NULL OR peer.Id = $peer) AND $kind IN (0,3)
                AND ($chatGrantUser IS NULL OR peer.Id IN ({GrantedChatIds}))
                AND ($since IS NULL OR transcript.ObservedAt >= $since) AND ($before IS NULL OR transcript.ObservedAt <= $before)
            UNION ALL
            SELECT batch.ObservedAt, reaction.BatchId, reaction.Ordinal, 4, peer.Id, reaction.SourceId, peer.Name,
                NULL, document.ObservationId, NULL, batch.Origin, NULL, document.ObservationId
            FROM CaptureBatch AS batch
            JOIN ArchivedReactionSnapshot AS reaction ON reaction.WorkspaceId = batch.WorkspaceId
                AND reaction.AccountId = batch.AccountId AND reaction.BatchId = batch.Id
            JOIN Peer AS peer ON peer.WorkspaceId = reaction.WorkspaceId AND peer.AccountId = reaction.AccountId AND peer.Id = reaction.PeerId
            JOIN Message AS message ON message.WorkspaceId = reaction.WorkspaceId AND message.AccountId = reaction.AccountId
                AND message.PeerId = reaction.PeerId AND message.SourceId = reaction.SourceId
            LEFT JOIN SearchDocument AS document ON document.WorkspaceId = message.WorkspaceId AND document.AccountId = message.AccountId
                AND document.MessageId = message.Id
            JOIN ArchivedReactionSnapshot AS previous ON previous.WorkspaceId = reaction.WorkspaceId
                AND previous.AccountId = reaction.AccountId AND previous.PeerId = reaction.PeerId AND previous.SourceId = reaction.SourceId
                AND (previous.BatchId, previous.Ordinal) = (
                    SELECT older.BatchId, older.Ordinal FROM ArchivedReactionSnapshot AS older
                    WHERE older.WorkspaceId = reaction.WorkspaceId AND older.AccountId = reaction.AccountId
                        AND older.PeerId = reaction.PeerId AND older.SourceId = reaction.SourceId
                        AND (older.BatchId, older.Ordinal) < (reaction.BatchId, reaction.Ordinal)
                    ORDER BY older.BatchId DESC, older.Ordinal DESC LIMIT 1)
            WHERE batch.WorkspaceId = $workspace AND batch.AccountId = $account AND reaction.Earlier = 1
                AND ($seen IS NULL OR reaction.BatchId > $seen)
                AND ($peer IS NULL OR peer.Id = $peer) AND $kind IN (0,4)
                AND ($chatGrantUser IS NULL OR peer.Id IN ({GrantedChatIds}))
                AND ($since IS NULL OR batch.ObservedAt >= $since) AND ($before IS NULL OR batch.ObservedAt <= $before)
                AND EXISTS (
                    SELECT 1 FROM json_each(previous.Counts) AS oldCount
                    WHERE json_extract(oldCount.value, '$.count') > COALESCE((
                        SELECT json_extract(newCount.value, '$.count') FROM json_each(reaction.Counts) AS newCount
                        WHERE json_extract(newCount.value, '$.kind') = json_extract(oldCount.value, '$.kind')
                            AND json_extract(newCount.value, '$.value') = json_extract(oldCount.value, '$.value')
                    ), 0))
        )
        """;

    public ReaderChangeResults ReadChangeRows(ArchiveDbContext db, AccountArchive scope, long? chat, ReaderChangeKind kind,
        long? since, ReaderChangeCursor? before, long? seen, long? selectedChatsUser)
    {
        using var command = ScopedReadCommand(db, scope, chat, selectedChatsUser);
        command.Parameters.AddWithValue("$kind", (int)kind);
        command.Parameters.AddWithValue("$since", (object?)since ?? DBNull.Value);
        command.Parameters.AddWithValue("$before", (object?)before?.ObservedAt ?? DBNull.Value);
        command.Parameters.AddWithValue("$commit", (object?)before?.Commit ?? DBNull.Value);
        command.Parameters.AddWithValue("$ordinal", (object?)before?.Ordinal ?? DBNull.Value);
        command.Parameters.AddWithValue("$beforeKind", (object?)(int?)before?.Kind ?? DBNull.Value);
        command.Parameters.AddWithValue("$seen", DBNull.Value);
        command.Parameters.AddWithValue("$limit", ChangePageSize + 1);
        command.CommandText = ChangeQuery + """

            SELECT page.At, page.CommitId, page.Ordinal, page.Kind, page.Chat, page.Message, page.ChatName,
                COALESCE(page.Preview, substr(content.Body, 1, 160)), page.Observation, page.Recording, page.Provenance, page.Source,
                content.TextEntities
            FROM (
                SELECT * FROM changes
                WHERE $before IS NULL OR (At, CommitId, Ordinal, Kind) < ($before, $commit, $ordinal, $beforeKind)
                ORDER BY At DESC, CommitId DESC, Ordinal DESC, Kind DESC LIMIT $limit
            ) AS page
            LEFT JOIN MessageObservationRow AS content ON content.WorkspaceId = $workspace AND content.AccountId = $account
                AND content.Id = page.PreviewObservation
            ORDER BY page.At DESC, page.CommitId DESC, page.Ordinal DESC, page.Kind DESC
            """;
        var rows = new List<ReaderChangeItem>(ChangePageSize + 1);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                rows.Add(new(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), (ReaderChangeKind)reader.GetInt32(3)),
                    new(reader.GetInt64(4), reader.GetInt64(5)), reader.GetString(6), ArchivedTextPreview.Conceal(MaybeText(7), MaybeText(12)),
                    MaybeId(8), MaybeId(9),
                    (ReaderProvenance)reader.GetInt32(10), MaybeText(11)));

            string? MaybeText(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
            long? MaybeId(int index) => reader.IsDBNull(index) ? null : reader.GetInt64(index);
        }
        int? unseen = seen is { } marked ? CountUnseen(command, marked) : null;
        return new(rows.Take(ChangePageSize).ToArray(), rows.Count > ChangePageSize ? rows[ChangePageSize - 1].Cursor : null, unseen);
    }

    private static int CountUnseen(SqliteCommand command, long seen)
    {
        // The account marker is independent of the current display filters.
        command.Parameters["$kind"].Value = (int)ReaderChangeKind.All;
        command.Parameters["$since"].Value = DBNull.Value;
        command.Parameters["$before"].Value = DBNull.Value;
        command.Parameters["$limit"].Value = UnseenLimit;
        command.Parameters["$seen"].Value = seen;
        command.CommandText = ChangeQuery + """

            SELECT COUNT(*) FROM (SELECT 1 FROM changes WHERE CommitId > $seen LIMIT $limit)
            """;
        return checked((int)(long)command.ExecuteScalar()!);
    }
}
