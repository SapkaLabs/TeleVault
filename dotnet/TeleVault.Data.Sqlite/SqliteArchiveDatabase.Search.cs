using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TeleVault.Data;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveDatabase
{
    private const int MessagePageSize = 20;
    private const int ChatPageSize = 20;
    private const int CountLimit = 1001;
    private const string GrantedChatIds = """
        SELECT PeerId FROM TelegramChatGrant
        WHERE WorkspaceId = $workspace AND UserId = $chatGrantUser AND AccountId = $account
        """;

    public ReaderSearchResult Search(ArchiveDbContext db, AccountArchive scope, ReaderSearchQuery query, string[] terms, long? selectedChatsUser)
    {
        string[] quoted = terms.Select(term => "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"").ToArray();
        string prefixes = string.Join(" AND ", quoted.Select(term => term + "*"));
        var messages = SearchMessages(db, scope, query, prefixes, selectedChatsUser);
        var chats = query.TagScope is null && query.Topic is null ? SearchChats(db, scope, query, prefixes, selectedChatsUser)
            : (Hits: Array.Empty<ReaderChatHit>(), Count: 0L, Next: (long?)null);
        var transcripts = query.TagScope is null ? SearchTranscripts(db, scope, query, prefixes, selectedChatsUser)
            : (Hits: Array.Empty<ReaderTranscriptHit>(), Count: 0L, Next: (long?)null);
        return new(scope.AccountId, chats.Hits, messages.Hits, messages.Count, chats.Count, chats.Next, messages.Next,
            transcripts.Hits, transcripts.Count, transcripts.Next);
    }

    public void RebuildSearch(ArchiveDbContext db)
    {
        db.Database.ExecuteSqlRaw("INSERT INTO SearchDocumentIndex(SearchDocumentIndex) VALUES ('rebuild')");
        db.Database.ExecuteSqlRaw("INSERT INTO PeerNameIndex(PeerNameIndex) VALUES ('rebuild')");
        db.Database.ExecuteSqlRaw("INSERT INTO ArchivedTranscriptIndex(ArchivedTranscriptIndex) VALUES ('rebuild')");
    }

    private static (IReadOnlyList<ReaderSearchHit> Hits, long Count, long? Next) SearchMessages(ArchiveDbContext db,
        AccountArchive scope, ReaderSearchQuery query, string term, long? selectedChatsUser)
    {
        const string scoped = $"""
            FROM SearchDocumentIndex
            JOIN SearchDocument AS document ON document.Id = SearchDocumentIndex.rowid
            JOIN Peer AS peer ON peer.WorkspaceId = document.WorkspaceId AND peer.AccountId = document.AccountId AND peer.Id = document.PeerId
            WHERE SearchDocumentIndex MATCH $term AND document.WorkspaceId = $workspace AND document.AccountId = $account
                AND ($peer IS NULL OR document.PeerId = $peer)
                AND ($chatGrantUser IS NULL OR document.PeerId IN ({GrantedChatIds}))
                AND ($topic IS NULL OR document.TopicId = $topic OR ($topic = $general AND document.TopicId IS NULL))
            """;
        string matches = query.TagScope is null ? scoped : scoped + "\n AND reader_has_tag(document.Body, $tag)";
        if (query.TagScope == ReaderTagScope.Mine)
            matches += """

                AND EXISTS (
                    SELECT 1 FROM MessageObservationRow AS observation
                    WHERE observation.WorkspaceId = document.WorkspaceId AND observation.AccountId = document.AccountId
                        AND observation.Id = document.ObservationId AND observation.Outgoing = 1)
                """;
        using var command = SearchCommand(db, scope, query.Chat, term, selectedChatsUser);
        command.Parameters.AddWithValue("$topic", (object?)query.Topic ?? DBNull.Value);
        command.Parameters.AddWithValue("$general", CapturedForumTopic.GeneralId);
        if (query.TagScope is not null)
        {
            ((SqliteConnection)command.Connection!).CreateFunction<string, string, bool>("reader_has_tag", ReaderTag.Contains, isDeterministic: true);
            command.Parameters.AddWithValue("$tag", query.Text);
        }
        command.Parameters.AddWithValue("$count_limit", CountLimit);
        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 {matches} LIMIT $count_limit)";
        long count = (long)command.ExecuteScalar()!;
        command.Parameters.AddWithValue("$after", (object?)query.After ?? DBNull.Value);
        if (query.ChatAfter.HasValue || query.TranscriptAfter.HasValue)
            return ([], count, null);
        command.Parameters.AddWithValue("$limit", MessagePageSize + 1);
        command.CommandText = $"""
            WITH boundary AS (
                SELECT COALESCE(SentAt, -9223372036854775808) AS SentAt
                FROM SearchDocument WHERE WorkspaceId = $workspace AND AccountId = $account AND Id = $after
                    AND ($peer IS NULL OR PeerId = $peer)
                    AND ($chatGrantUser IS NULL OR PeerId IN ({GrantedChatIds}))
                    AND ($topic IS NULL OR TopicId = $topic OR ($topic = $general AND TopicId IS NULL))
            )
            SELECT document.Id, document.PeerId, document.SourceId, document.ObservationId, peer.Name,
                snippet(SearchDocumentIndex, 0, '', '', ' … ', 16), document.SentAt, document.Deleted,
                (SELECT original.TextEntities FROM MessageObservationRow AS original
                    WHERE original.WorkspaceId = document.WorkspaceId AND original.AccountId = document.AccountId
                        AND original.Id = document.ObservationId)
            {matches}
                AND ($after IS NULL OR (COALESCE(document.SentAt, -9223372036854775808), document.Id) <
                    ((SELECT SentAt FROM boundary), $after))
            ORDER BY document.SentAt DESC, document.Id DESC LIMIT $limit
            """;
        var rows = new List<ReaderSearchHit>(MessagePageSize + 1);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetInt64(0), new(reader.GetInt64(1), reader.GetInt64(2)), reader.GetInt64(3),
                reader.GetString(4), ArchivedTextPreview.Conceal(reader.GetString(5), reader.IsDBNull(8) ? null : reader.GetString(8))!,
                reader.IsDBNull(6) ? null : reader.GetInt64(6), reader.GetBoolean(7)));
        return (rows.Take(MessagePageSize).ToArray(), count, rows.Count > MessagePageSize ? rows[MessagePageSize - 1].Key : null);
    }

    private static (IReadOnlyList<ReaderChatHit> Hits, long Count, long? Next) SearchChats(ArchiveDbContext db,
        AccountArchive scope, ReaderSearchQuery query, string term, long? selectedChatsUser)
    {
        const string matches = $"""
            FROM Peer AS peer
            WHERE peer.WorkspaceId = $workspace AND peer.AccountId = $account
                AND (peer.SearchId IN (SELECT rowid FROM PeerNameIndex WHERE PeerNameIndex MATCH $term)
                    OR ($alias IS NOT NULL AND EXISTS (
                       SELECT 1 FROM TelegramPeerAlias AS alias WHERE alias.WorkspaceId = peer.WorkspaceId
                         AND alias.AccountId = peer.AccountId AND alias.PeerId = peer.Id AND alias.Name GLOB $alias)))
                AND ($peer IS NULL OR peer.Id = $peer)
                AND ($chatGrantUser IS NULL OR peer.Id IN ({GrantedChatIds}))
                AND (peer.Selected OR EXISTS (SELECT 1 FROM SearchDocument AS document
                    WHERE document.WorkspaceId = peer.WorkspaceId AND document.AccountId = peer.AccountId AND document.PeerId = peer.Id))
            """;
        using var command = SearchCommand(db, scope, query.Chat, term, selectedChatsUser);
        var alias = TelegramAlias.Normalized(query.Text.Trim().TrimStart('@'));
        command.Parameters.AddWithValue("$alias", alias is null ? DBNull.Value : (object)(alias + "*"));
        command.Parameters.AddWithValue("$count_limit", CountLimit);
        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 {matches} LIMIT $count_limit)";
        long count = (long)command.ExecuteScalar()!;
        if (query.After.HasValue || query.TranscriptAfter.HasValue)
            return ([], count, null);
        command.Parameters.AddWithValue("$after", (object?)query.ChatAfter ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", ChatPageSize + 1);
        command.CommandText = $"""
            SELECT peer.Id, peer.Name {matches}
                AND ($after IS NULL OR peer.Id > $after)
            ORDER BY peer.Id LIMIT $limit
            """;
        var rows = new List<ReaderChatHit>(ChatPageSize + 1);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetInt64(0), reader.GetString(1)));
        return (rows.Take(ChatPageSize).ToArray(), count, rows.Count > ChatPageSize ? rows[ChatPageSize - 1].Id : null);
    }

    private static (IReadOnlyList<ReaderTranscriptHit> Hits, long Count, long? Next) SearchTranscripts(ArchiveDbContext db,
        AccountArchive scope, ReaderSearchQuery query, string term, long? selectedChatsUser)
    {
        const string matches = $"""
            FROM ArchivedTranscriptIndex
            JOIN ArchivedTranscript AS transcript ON transcript.Id = ArchivedTranscriptIndex.rowid
            JOIN MediaRevision AS media ON media.WorkspaceId = transcript.WorkspaceId
                AND media.AccountId = transcript.AccountId AND media.Id = transcript.MediaId
            JOIN MessageObservationRow AS observation ON observation.WorkspaceId = media.WorkspaceId
                AND observation.AccountId = media.AccountId AND observation.Id = media.ObservationId
            JOIN Message AS message ON message.WorkspaceId = observation.WorkspaceId
                AND message.AccountId = observation.AccountId AND message.Id = observation.MessageId
            LEFT JOIN CurrentConversation AS current ON $topic IS NOT NULL
                AND current.WorkspaceId = message.WorkspaceId
                AND current.AccountId = message.AccountId AND current.MessageId = message.Id
            JOIN Peer AS peer ON peer.WorkspaceId = message.WorkspaceId AND peer.AccountId = message.AccountId AND peer.Id = message.PeerId
            WHERE ArchivedTranscriptIndex MATCH $term AND transcript.WorkspaceId = $workspace AND transcript.AccountId = $account
                AND ($peer IS NULL OR peer.Id = $peer)
                AND ($chatGrantUser IS NULL OR peer.Id IN ({GrantedChatIds}))
                AND ($topic IS NULL OR COALESCE(current.TopicId, observation.TopicId, $general) = $topic)
                AND NOT EXISTS (SELECT 1 FROM ArchivedTranscript AS newer WHERE newer.WorkspaceId = transcript.WorkspaceId
                    AND newer.AccountId = transcript.AccountId AND newer.MediaId = transcript.MediaId AND newer.Id > transcript.Id)
            """;
        using var command = SearchCommand(db, scope, query.Chat, term, selectedChatsUser);
        command.Parameters.AddWithValue("$topic", (object?)query.Topic ?? DBNull.Value);
        command.Parameters.AddWithValue("$general", CapturedForumTopic.GeneralId);
        command.Parameters.AddWithValue("$count_limit", CountLimit);
        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 {matches} LIMIT $count_limit)";
        long count = (long)command.ExecuteScalar()!;
        if (query.After.HasValue || query.ChatAfter.HasValue)
            return ([], count, null);
        command.Parameters.AddWithValue("$after", (object?)query.TranscriptAfter ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", MessagePageSize + 1);
        command.CommandText = $"""
            SELECT transcript.Id, peer.Id, message.SourceId, media.Id, peer.Name,
                snippet(ArchivedTranscriptIndex, 0, '', '', ' … ', 20), transcript.Source, transcript.ObservedAt
            {matches}
                AND ($after IS NULL OR transcript.Id < $after)
            ORDER BY transcript.Id DESC LIMIT $limit
            """;
        var rows = new List<ReaderTranscriptHit>(MessagePageSize + 1);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetInt64(0), new(reader.GetInt64(1), reader.GetInt64(2)), reader.GetInt64(3), reader.GetString(4),
                reader.GetString(5), reader.GetString(6), reader.GetInt64(7)));
        return (rows.Take(MessagePageSize).ToArray(), count, rows.Count > MessagePageSize ? rows[MessagePageSize - 1].Key : null);
    }

    private static SqliteCommand SearchCommand(ArchiveDbContext db, AccountArchive scope, long? peer, string term, long? selectedChatsUser)
    {
        var command = ScopedReadCommand(db, scope, peer, selectedChatsUser);
        command.Parameters.AddWithValue("$term", term);
        return command;
    }

    private static SqliteCommand ScopedReadCommand(ArchiveDbContext db, AccountArchive scope, long? peer, long? selectedChatsUser)
    {
        var command = ((SqliteConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        command.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
        command.Parameters.AddWithValue("$account", scope.AccountId);
        command.Parameters.AddWithValue("$peer", (object?)peer ?? DBNull.Value);
        command.Parameters.AddWithValue("$chatGrantUser", (object?)selectedChatsUser ?? DBNull.Value);
        return command;
    }
}
