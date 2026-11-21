using System.Text;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    private const int ReaderSearchPageSize = 30;
    private const int ReaderChatSearchPageSize = 20;

    internal string ReaderFolder => Path.GetDirectoryName(_writer.DataSource)!;

    internal ReaderSearchResult SearchReader(AccountArchive scope, ReaderSearchQuery query)
    {
        string[] words = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 16 || Encoding.UTF8.GetByteCount(query.Text.Trim()) > 256 ||
            query.Chat is <= 0 || query.After is <= 0 || query.ChatAfter is <= 0 || query.After.HasValue && query.ChatAfter.HasValue)
            throw new ArgumentException("Invalid archive search.");

        var quoted = words.Where(word => word.EnumerateRunes().Any(rune => Rune.IsLetter(rune) || Rune.IsNumber(rune)))
            .Select(word => "\"" + word.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"").ToArray();

        return ReadReaderPage(snapshot =>
        {
            RequireReaderAccount(snapshot, scope);
            if (query.Chat is { } chat)
                RequireReaderChat(snapshot, scope, chat);
            if (quoted.Length == 0)
                return new ReaderSearchResult(scope.AccountId, [], [], 0, 0, null, null);

            var (messages, messageCount, next) = SearchReaderMessages(snapshot, scope, query, string.Join(" AND ", quoted));
            var (chats, chatCount, chatNext) = SearchReaderChats(snapshot, scope, query, string.Join(" AND ", quoted.Select(term => term + "*")));
            return new ReaderSearchResult(scope.AccountId, chats, messages, messageCount, chatCount, chatNext, next);
        });
    }

    private static (List<ReaderSearchHit> Hits, long Count, long? Next) SearchReaderMessages(SqliteTransaction snapshot,
        AccountArchive scope, ReaderSearchQuery query, string search)
    {
        const string matches = """
            FROM reader_message_fts
            JOIN reader_documents AS document ON document.id = reader_message_fts.rowid
            JOIN chats AS chat ON chat.workspace_id = document.workspace_id AND chat.account_id = document.account_id
                AND chat.id = document.chat_id
            WHERE reader_message_fts MATCH $search AND document.workspace_id = $workspace AND document.account_id = $account
                AND ($chat IS NULL OR document.chat_id = $chat)
            """;
        using var command = ReaderCommand(snapshot, $"SELECT count(*) {matches}", ("$search", search),
            ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", query.Chat));
        long count = (long)command.ExecuteScalar()!;
        command.CommandText = $"""
            SELECT document.id, document.chat_id, document.message_id, document.observation, chat.name,
                snippet(reader_message_fts, 0, '', '', ' … ', 16), document.sent_at, document.deleted
            {matches}
                AND ($after IS NULL OR document.id < $after)
            ORDER BY document.id DESC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$after", (object?)query.After ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", ReaderSearchPageSize + 1);
        var hits = ReadRows(command, row => new ReaderSearchHit(row.GetInt64(0), new ReaderAnchor(row.GetInt64(1), row.GetInt64(2)),
            row.GetInt64(3), row.GetString(4), row.GetString(5), ReaderNumber(row, 6), row.GetBoolean(7)));
        long? next = hits.Count > ReaderSearchPageSize ? hits[ReaderSearchPageSize - 1].Key : null;
        if (next.HasValue)
            hits.RemoveAt(ReaderSearchPageSize);
        return (hits, count, next);
    }

    private static (List<ReaderChatHit> Hits, long Count, long? Next) SearchReaderChats(SqliteTransaction snapshot,
        AccountArchive scope, ReaderSearchQuery query, string search)
    {
        const string matches = """
            FROM reader_chat_fts JOIN chats AS chat ON chat.rowid = reader_chat_fts.rowid
            WHERE reader_chat_fts MATCH $search AND chat.workspace_id = $workspace AND chat.account_id = $account
                AND ($chat IS NULL OR chat.id = $chat) AND (chat.selected OR EXISTS (
                    SELECT 1 FROM reader_documents AS document WHERE document.workspace_id = chat.workspace_id
                    AND document.account_id = chat.account_id AND document.chat_id = chat.id))
            """;
        using var command = ReaderCommand(snapshot, $"SELECT count(*) {matches}", ("$search", search),
            ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", query.Chat));
        long count = (long)command.ExecuteScalar()!;
        if (query.After.HasValue)
            return ([], count, null);

        command.CommandText = $"""
            SELECT chat.id, chat.name {matches}
                AND ($after IS NULL OR chat.id > $after)
            ORDER BY chat.id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$after", (object?)query.ChatAfter ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", ReaderChatSearchPageSize + 1);
        var hits = ReadRows(command, row => new ReaderChatHit(row.GetInt64(0), row.GetString(1)));
        long? next = hits.Count > ReaderChatSearchPageSize ? hits[ReaderChatSearchPageSize - 1].Id : null;
        if (next.HasValue)
            hits.RemoveAt(ReaderChatSearchPageSize);
        return (hits, count, next);
    }

    internal ReaderPreferences ReadReaderPreferences(long workspace) => ReadReaderPage(snapshot => ReadReaderPreferences(snapshot, workspace));

    internal ReaderPreferences SaveReaderPreferences(long workspace, ReaderPreferenceChange change)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            using var initialize = ReaderCommand(transaction,
                "INSERT OR IGNORE INTO reader_preferences (workspace_id) VALUES ($workspace)", ("$workspace", workspace));
            initialize.ExecuteNonQuery();

            switch (change)
            {
                case ReaderPreferenceChange.Location location:
                    var scope = new AccountArchive(workspace, location.Account);
                    if (location.Chat is { } chat)
                        RequireReaderChat(transaction, scope, chat);
                    else
                        RequireReaderAccount(transaction, scope);
                    using (var command = ReaderCommand(transaction, """
                        UPDATE reader_preferences SET last_account = $account, last_chat = $chat WHERE workspace_id = $workspace
                        """, ("$workspace", workspace), ("$account", location.Account), ("$chat", location.Chat)))
                        command.ExecuteNonQuery();
                    break;
                case ReaderPreferenceChange.SetTheme theme:
                    if (theme.ExpectedRevision < 0 || !Enum.IsDefined(theme.Theme))
                        throw new ArgumentException("Invalid reader theme.");
                    using (var command = ReaderCommand(transaction, """
                        UPDATE reader_preferences SET theme = $theme, theme_revision = theme_revision + 1
                        WHERE workspace_id = $workspace AND theme_revision = $expected
                        """, ("$workspace", workspace), ("$theme", (int)theme.Theme), ("$expected", theme.ExpectedRevision)))
                    {
                        if (command.ExecuteNonQuery() != 1)
                            throw new ReaderPreferenceConflictException();
                    }
                    break;
                default:
                    throw new ArgumentException("Unknown reader preference.");
            }

            var saved = ReadReaderPreferences(transaction, workspace);
            transaction.Commit();
            return saved;
        }
    }

    private static ReaderPreferences ReadReaderPreferences(SqliteTransaction snapshot, long workspace)
    {
        using var command = ReaderCommand(snapshot, """
            SELECT account.id, chat.id, preference.theme, preference.theme_revision,
                (preference.last_account IS NOT NULL AND account.id IS NULL)
                OR (preference.last_chat IS NOT NULL AND chat.id IS NULL)
            FROM reader_preferences AS preference
            LEFT JOIN accounts AS account ON account.workspace_id = preference.workspace_id AND account.id = preference.last_account
            LEFT JOIN chats AS chat ON chat.workspace_id = preference.workspace_id AND chat.account_id = account.id
                AND chat.id = preference.last_chat
            WHERE preference.workspace_id = $workspace
            """, ("$workspace", workspace));
        using var row = command.ExecuteReader();
        if (!row.Read())
            return new ReaderPreferences(null, null, false, ReaderTheme.System, 0);
        var theme = (ReaderTheme)row.GetInt32(2);
        if (!Enum.IsDefined(theme))
            throw new InvalidDataException("The archive reader theme is invalid.");
        return new ReaderPreferences(ReaderNumber(row, 0), ReaderNumber(row, 1), row.GetBoolean(4), theme, row.GetInt64(3));
    }
}
