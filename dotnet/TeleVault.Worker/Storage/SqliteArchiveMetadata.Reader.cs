using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    private const int RosterPageSize = 100;
    private const string ReaderChatFields = """
        chat.account_id, account.name AS account_name, chat.id, chat.name, chat.selected,
        COALESCE(policy.desired_revision, 0) AS desired, COALESCE(policy.applied_revision, 0) AS applied, source.peer_kind
        """;
    private const string ReaderChatSource = """
        FROM chats AS chat
        JOIN accounts AS account ON account.workspace_id = chat.workspace_id AND account.id = chat.account_id
        LEFT JOIN capture_policy AS policy ON policy.workspace_id = chat.workspace_id AND policy.account_id = chat.account_id
        LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id AND source.account_id = chat.account_id
            AND source.chat_id = chat.id
        """;

    internal IReadOnlyList<ReaderAccount> ReadReaderAccounts(long workspace) => ReadReaderPage(snapshot =>
    {
        using var command = ReaderCommand(snapshot, """
            SELECT id, name FROM accounts WHERE workspace_id = $workspace ORDER BY name COLLATE NOCASE, id
            """, ("$workspace", workspace));
        return ReadRows(command, row => new ReaderAccount(row.GetInt64(0), row.GetString(1)));
    });

    internal ReaderSnapshot ReadReaderSnapshot(long workspace, (long Account, long Chat)? conversation = null) =>
        ReadReaderPage(snapshot =>
        {
            using var roster = ReaderCommand(snapshot, $"""
                SELECT {ReaderChatFields}
                {ReaderChatSource}
                WHERE chat.workspace_id = $workspace AND (source.chat_id IS NULL OR chat.selected OR EXISTS (
                    SELECT 1 FROM reader_current AS message WHERE message.workspace_id = chat.workspace_id
                    AND message.account_id = chat.account_id AND message.chat_id = chat.id))
                ORDER BY chat.name COLLATE NOCASE, chat.account_id, chat.id LIMIT 200
                """, ("$workspace", workspace));
            var chats = ReadRows(roster, ReadReaderChat);
            if (conversation is not { } selected)
                return new ReaderSnapshot(chats, [], null, ReadArchiveCursor(snapshot, workspace));

            var scope = new AccountArchive(workspace, selected.Account);
            long lead = selected.Chat;
            RequireReaderChat(snapshot, scope, lead);
            var migration = ReadReaderMigration(snapshot, scope, lead);
            long? related = migration?.RelatedChat(lead);
            long predecessor = related.HasValue ? migration!.Predecessor : lead;
            using var messages = ReaderCommand(snapshot, """
                SELECT id, body, chat_id FROM (
                    SELECT id, body, id AS source_order, chat_id FROM message_observations
                    WHERE workspace_id = $workspace AND account_id = $account AND chat_id IN ($chat, $related)
                    UNION ALL
                    SELECT -observation.id,
                        CASE WHEN observation.deleted THEN 'Deleted in Telegram' ELSE COALESCE(observation.body, '') END,
                        current.message_id, current.chat_id
                    FROM current_message AS current
                    JOIN captured_observation AS observation ON observation.id = current.observation_id
                    WHERE current.workspace_id = $workspace AND current.account_id = $account AND current.chat_id IN ($chat, $related)
                )
                ORDER BY CASE WHEN chat_id = $predecessor THEN 0 ELSE 1 END DESC, source_order DESC LIMIT 100
                """, ("$workspace", workspace), ("$account", scope.AccountId), ("$chat", lead), ("$related", related),
                ("$predecessor", predecessor));
            var rows = ReadRows(messages, row => new ReaderSnapshotMessage(row.GetInt64(0), row.GetString(1),
                related.HasValue ? row.GetInt64(2) : null));
            rows.Reverse();
            var cursor = ReadArchiveCursor(snapshot, workspace);
            return new ReaderSnapshot(chats, rows, migration, cursor);
        });

    internal ReaderRoster ReadReaderRoster(AccountArchive scope, ReaderRosterCursor? after)
    {
        if (after is { Time: < 0 } or { Chat: <= 0 })
            throw new ArgumentException("Invalid roster cursor.");

        return ReadReaderPage(snapshot =>
        {
            RequireReaderAccount(snapshot, scope);
            using var command = ReaderCommand(snapshot, $"""
                WITH visible AS (
                    SELECT {ReaderChatFields},
                        (SELECT CASE WHEN current.deleted THEN 'Deleted in Telegram' ELSE substr(current.body, 1, 140) END
                         FROM reader_current AS current WHERE current.workspace_id = chat.workspace_id
                         AND current.account_id = chat.account_id AND current.chat_id = chat.id
                         ORDER BY current.message_id DESC LIMIT 1) AS preview,
                        (SELECT MAX(current.sent_at) FROM reader_current AS current WHERE current.workspace_id = chat.workspace_id
                         AND current.account_id = chat.account_id AND current.chat_id = chat.id) AS source_time
                    {ReaderChatSource}
                    WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND (
                        chat.selected OR source.chat_id IS NULL OR EXISTS (
                            SELECT 1 FROM reader_current AS current WHERE current.workspace_id = chat.workspace_id
                            AND current.account_id = chat.account_id AND current.chat_id = chat.id))
                )
                SELECT * FROM visible WHERE $time IS NULL OR (COALESCE(source_time, 0), id) < ($time, $chat)
                ORDER BY COALESCE(source_time, 0) DESC, id DESC LIMIT $limit
                """, ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$time", after?.Time),
                ("$chat", after?.Chat), ("$limit", RosterPageSize + 1));
            var chats = ReadRows(command, row => new ReaderRosterChat(row.GetInt64(0), row.GetString(1), row.GetInt64(2),
                row.GetString(3), row.GetBoolean(4), row.GetInt64(5), row.GetInt64(6), ReadReaderPeer(row),
                ReaderText(row, 8), ReaderNumber(row, 9)));
            if (chats.Count <= RosterPageSize)
                return new ReaderRoster(chats, null);
            chats.RemoveAt(RosterPageSize);
            var last = chats[^1];
            return new ReaderRoster(chats, new ReaderRosterCursor(last.SourceTime ?? 0, last.Chat));
        });
    }

    private T ReadReaderPage<T>(Func<SqliteTransaction, T> read)
    {
        using var connection = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = connection.BeginTransaction(deferred: true);
        return read(snapshot);
    }

    private static SqliteCommand ReaderCommand(SqliteTransaction snapshot, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static List<T> ReadRows<T>(SqliteCommand command, Func<SqliteDataReader, T> read)
    {
        using var rows = command.ExecuteReader();
        var values = new List<T>();
        while (rows.Read())
            values.Add(read(rows));
        return values;
    }

    private static ReaderChat ReadReaderChat(SqliteDataReader row) => new(row.GetInt64(0), row.GetString(1), row.GetInt64(2),
        row.GetString(3), row.GetBoolean(4), row.GetInt64(5), row.GetInt64(6), ReadReaderPeer(row));

    private static ReaderPeerKind? ReadReaderPeer(SqliteDataReader row) =>
        row.IsDBNull(7) ? null : (ReaderPeerKind)row.GetInt32(7);

    private static long? ReaderNumber(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetInt64(column);
    private static string? ReaderText(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private static void RequireReaderAccount(SqliteTransaction snapshot, AccountArchive scope)
    {
        using var command = ReaderCommand(snapshot, "SELECT 1 FROM accounts WHERE workspace_id = $workspace AND id = $account",
            ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId));
        if (command.ExecuteScalar() is null)
            throw new KeyNotFoundException("The archive account was not found.");
    }

    private static ReaderChat RequireReaderChat(SqliteTransaction snapshot, AccountArchive scope, long chat)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chat);
        using var command = ReaderCommand(snapshot, $"""
            SELECT {ReaderChatFields}
            {ReaderChatSource}
            WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id = $chat
            """, ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", chat));
        using var row = command.ExecuteReader();
        return row.Read() ? ReadReaderChat(row) : throw new KeyNotFoundException("The archive chat was not found.");
    }

    private static ReaderMigration? ReadReaderMigration(SqliteTransaction snapshot, AccountArchive scope, long chat)
    {
        using var command = ReaderCommand(snapshot, """
            SELECT migration.predecessor, predecessor.name, migration.successor, successor.name, migration.status
            FROM capture_migration AS migration
            JOIN chats AS predecessor ON predecessor.workspace_id = migration.workspace_id
                AND predecessor.account_id = migration.account_id AND predecessor.id = migration.predecessor
            LEFT JOIN chats AS successor ON successor.workspace_id = migration.workspace_id
                AND successor.account_id = migration.account_id AND successor.id = migration.successor
            WHERE migration.workspace_id = $workspace AND migration.account_id = $account
                AND (migration.predecessor = $chat OR migration.successor = $chat)
            ORDER BY migration.verified_batch IS NULL, migration.first_batch LIMIT 2
            """, ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId), ("$chat", chat));
        using var row = command.ExecuteReader();
        if (!row.Read())
            return null;
        var state = row.GetInt32(4) switch
        {
            2 => ReaderMigrationState.Unverified,
            4 => ReaderMigrationState.Inherited,
            5 => ReaderMigrationState.KeptUnselected,
            6 => ReaderMigrationState.NeedsSelection,
            _ => ReaderMigrationState.Verified,
        };
        var view = new ReaderMigration(row.GetInt64(0), row.GetString(1), ReaderNumber(row, 2), ReaderText(row, 3), state);
        return row.Read() && !row.IsDBNull(2)
            ? view with { Successor = null, SuccessorName = null, State = ReaderMigrationState.NeedsSelection }
            : view;
    }
}
