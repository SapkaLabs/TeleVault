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

    public ReaderSearchResult Search(ArchiveDbContext db, AccountArchive scope, ReaderSearchQuery query, string[] terms)
    {
        string[] quoted = terms.Select(term => "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"").ToArray();
        string prefixes = string.Join(" AND ", quoted.Select(term => term + "*"));
        var messages = SearchMessages(db, scope, query, prefixes);
        var chats = query.TagScope is null ? SearchChats(db, scope, query, prefixes) : (Hits: Array.Empty<ReaderChatHit>(), Count: 0L, Next: (long?)null);
        return new(scope.AccountId, chats.Hits, messages.Hits, messages.Count, chats.Count, chats.Next, messages.Next);
    }

    public void RebuildSearch(ArchiveDbContext db)
    {
        db.Database.ExecuteSqlRaw("INSERT INTO SearchDocumentIndex(SearchDocumentIndex) VALUES ('rebuild')");
        db.Database.ExecuteSqlRaw("INSERT INTO PeerNameIndex(PeerNameIndex) VALUES ('rebuild')");
    }

    private static (IReadOnlyList<ReaderSearchHit> Hits, long Count, long? Next) SearchMessages(ArchiveDbContext db,
        AccountArchive scope, ReaderSearchQuery query, string term)
    {
        const string scoped = """
            FROM SearchDocumentIndex
            JOIN SearchDocument AS document ON document.Id = SearchDocumentIndex.rowid
            JOIN Peer AS peer ON peer.WorkspaceId = document.WorkspaceId AND peer.AccountId = document.AccountId AND peer.Id = document.PeerId
            WHERE SearchDocumentIndex MATCH $term AND document.WorkspaceId = $workspace AND document.AccountId = $account
                AND ($peer IS NULL OR document.PeerId = $peer)
            """;
        string matches = query.TagScope is null ? scoped : scoped + "\n AND reader_has_tag(document.Body, $tag)";
        if (query.TagScope == ReaderTagScope.Mine)
            matches += """

                AND EXISTS (
                    SELECT 1 FROM MessageObservationRow AS observation
                    WHERE observation.WorkspaceId = document.WorkspaceId AND observation.AccountId = document.AccountId
                        AND observation.Id = document.ObservationId AND observation.Outgoing = 1)
                """;
        using var command = SearchCommand(db, scope, query.Chat, term);
        if (query.TagScope is not null)
        {
            ((SqliteConnection)command.Connection!).CreateFunction<string, string, bool>("reader_has_tag", ReaderTag.Contains, isDeterministic: true);
            command.Parameters.AddWithValue("$tag", query.Text);
        }
        command.Parameters.AddWithValue("$count_limit", CountLimit);
        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 {matches} LIMIT $count_limit)";
        long count = (long)command.ExecuteScalar()!;
        command.Parameters.AddWithValue("$after", (object?)query.After ?? DBNull.Value);
        if (query.ChatAfter.HasValue)
            return ([], count, null);
        command.Parameters.AddWithValue("$limit", MessagePageSize + 1);
        command.CommandText = $"""
            WITH boundary AS (
                SELECT COALESCE(SentAt, -9223372036854775808) AS SentAt
                FROM SearchDocument WHERE WorkspaceId = $workspace AND AccountId = $account AND Id = $after
                    AND ($peer IS NULL OR PeerId = $peer)
            )
            SELECT document.Id, document.PeerId, document.SourceId, document.ObservationId, peer.Name,
                snippet(SearchDocumentIndex, 0, '', '', ' … ', 16), document.SentAt, document.Deleted
            {matches}
                AND ($after IS NULL OR (COALESCE(document.SentAt, -9223372036854775808), document.Id) <
                    ((SELECT SentAt FROM boundary), $after))
            ORDER BY document.SentAt DESC, document.Id DESC LIMIT $limit
            """;
        var rows = new List<ReaderSearchHit>(MessagePageSize + 1);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            rows.Add(new(reader.GetInt64(0), new(reader.GetInt64(1), reader.GetInt64(2)), reader.GetInt64(3),
                reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetInt64(6), reader.GetBoolean(7)));
        return (rows.Take(MessagePageSize).ToArray(), count, rows.Count > MessagePageSize ? rows[MessagePageSize - 1].Key : null);
    }

    private static (IReadOnlyList<ReaderChatHit> Hits, long Count, long? Next) SearchChats(ArchiveDbContext db,
        AccountArchive scope, ReaderSearchQuery query, string term)
    {
        const string matches = """
            FROM Peer AS peer
            WHERE peer.WorkspaceId = $workspace AND peer.AccountId = $account
                AND (peer.SearchId IN (SELECT rowid FROM PeerNameIndex WHERE PeerNameIndex MATCH $term)
                    OR ($alias IS NOT NULL AND EXISTS (
                       SELECT 1 FROM TelegramPeerAlias AS alias WHERE alias.WorkspaceId = peer.WorkspaceId
                         AND alias.AccountId = peer.AccountId AND alias.PeerId = peer.Id AND alias.Name GLOB $alias)))
                AND ($peer IS NULL OR peer.Id = $peer)
                AND (peer.Selected OR EXISTS (SELECT 1 FROM SearchDocument AS document
                    WHERE document.WorkspaceId = peer.WorkspaceId AND document.AccountId = peer.AccountId AND document.PeerId = peer.Id))
            """;
        using var command = SearchCommand(db, scope, query.Chat, term);
        var alias = TelegramAlias.Normalized(query.Text.Trim().TrimStart('@'));
        command.Parameters.AddWithValue("$alias", alias is null ? DBNull.Value : (object)(alias + "*"));
        command.Parameters.AddWithValue("$count_limit", CountLimit);
        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 {matches} LIMIT $count_limit)";
        long count = (long)command.ExecuteScalar()!;
        if (query.After.HasValue)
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

    private static SqliteCommand SearchCommand(ArchiveDbContext db, AccountArchive scope, long? peer, string term)
    {
        var command = ((SqliteConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        command.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
        command.Parameters.AddWithValue("$account", scope.AccountId);
        command.Parameters.AddWithValue("$peer", (object?)peer ?? DBNull.Value);
        command.Parameters.AddWithValue("$term", term);
        return command;
    }
}
