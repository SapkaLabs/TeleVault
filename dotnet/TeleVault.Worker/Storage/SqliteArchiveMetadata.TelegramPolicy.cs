using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed record DiscoveredTelegramChat(TelegramPeer Peer, string Name);
internal sealed record TelegramPolicyRevisions(long Desired, long Applied);
internal sealed record TelegramCatalogChat(long Id, string Name, bool Selected, TelegramPeer? Peer);
internal sealed record TelegramCatalogPage(TelegramPolicyRevisions Revisions, IReadOnlyList<TelegramCatalogChat> Chats, long? Next);
internal sealed record TelegramSelectionEdit(long Chat, bool Selected);
internal sealed record TelegramLivePlan(LiveCaptureAuthority Authority, bool HasSelection, bool PolicyPending,
    IReadOnlyList<long> Channels);

internal sealed partial class SqliteArchiveMetadata
{
    internal TelegramCatalogPage ReadTelegramCatalog(AccountArchive scope, long after, string search)
    {
        if (after < 0 || Encoding.UTF8.GetByteCount(search) > 256)
            throw new ArgumentException("Invalid Telegram chat catalog page.");

        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        var revisions = ReadTelegramPolicyRevisions(snapshot, scope);
        using var command = CreateScopedCommand(reader, scope, """
            SELECT chat.id, chat.name, chat.selected, source.peer_kind, source.peer_id
            FROM chats AS chat LEFT JOIN chat_source AS source ON source.workspace_id = chat.workspace_id
                AND source.account_id = chat.account_id AND source.chat_id = chat.id
            WHERE chat.workspace_id = $workspace AND chat.account_id = $account AND chat.id > $after
                AND ($search = '' OR instr(lower(chat.name), lower($search)) > 0)
            ORDER BY chat.id LIMIT 101
            """);
        command.Transaction = snapshot;
        command.Parameters.AddWithValue("$after", after);
        command.Parameters.AddWithValue("$search", search);
        var chats = new List<TelegramCatalogChat>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
                chats.Add(new TelegramCatalogChat(rows.GetInt64(0), rows.GetString(1), rows.GetBoolean(2),
                    rows.IsDBNull(3) ? null : new TelegramPeer((TelegramPeerKind)rows.GetInt32(3), rows.GetInt64(4))));
        }

        long? next = chats.Count > 100 ? chats[99].Id : null;
        if (next.HasValue)
            chats.RemoveAt(100);
        return new TelegramCatalogPage(revisions, chats, next);
    }

    private static TelegramPolicyRevisions ReadTelegramPolicyRevisions(SqliteTransaction transaction, AccountArchive scope)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            SELECT COALESCE(policy.desired_revision, 0), COALESCE(policy.applied_revision, 0)
            FROM accounts AS account LEFT JOIN capture_policy AS policy
                ON policy.workspace_id = account.workspace_id AND policy.account_id = account.id
            WHERE account.workspace_id = $workspace AND account.id = $account
            """);
        command.Transaction = transaction;
        using var row = command.ExecuteReader();
        return row.Read() ? new TelegramPolicyRevisions(row.GetInt64(0), row.GetInt64(1))
            : throw new KeyNotFoundException("The Telegram account was not found.");
    }

    internal TelegramPolicyRevisions? TrySetTelegramSelection(AccountArchive scope, long expected, IReadOnlyList<TelegramSelectionEdit> edits)
    {
        if (expected < 0 || edits.Count is < 1 or > 256 || edits.Any(edit => edit.Chat <= 0) ||
            edits.Select(edit => edit.Chat).Distinct().Count() != edits.Count)
            throw new ArgumentException("Invalid Telegram chat selection.", nameof(edits));

        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var current = ReadTelegramPolicyRevisions(transaction, scope);
            if (current.Desired != expected)
                return null;

            using var command = CreateScopedCommand(_writer, scope, """
                SELECT selected FROM chats WHERE workspace_id = $workspace AND account_id = $account AND id = $chat
                """);
            command.Transaction = transaction;
            var chat = command.Parameters.AddWithValue("$chat", 0L);
            var changes = new List<TelegramSelectionEdit>();
            foreach (var edit in edits)
            {
                chat.Value = edit.Chat;
                if (command.ExecuteScalar() is not long selected)
                    throw new KeyNotFoundException("A Telegram chat was not found in this account.");
                if ((selected != 0) != edit.Selected)
                    changes.Add(edit);
            }
            if (changes.Count == 0)
                return current;

            long desired = checked(current.Desired + 1);
            command.Parameters.AddWithValue("$revision", desired);
            command.CommandText = """
                INSERT INTO capture_policy (workspace_id, account_id, desired_revision) VALUES ($workspace, $account, $revision)
                ON CONFLICT (workspace_id, account_id) DO UPDATE SET desired_revision = excluded.desired_revision;
                INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
                    VALUES ($workspace, $account, 0, $revision, 0, 0)
                ON CONFLICT (workspace_id, account_id) DO UPDATE SET policy_revision = excluded.policy_revision,
                    control_revision = work_account.control_revision + 1;
                """;
            command.ExecuteNonQuery();
            RequeueTelegramWork(transaction, scope);

            foreach (var edit in changes)
                ApplyTelegramSelection(transaction, scope, edit, desired);
            AppendNotification(transaction, scope, ArchiveResource.Account);
            transaction.Commit();
            return current with { Desired = desired };
        }
    }

    private static void ApplyTelegramSelection(SqliteTransaction transaction, AccountArchive scope,
        TelegramSelectionEdit edit, long revision)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            UPDATE chats SET selected = $selected WHERE workspace_id = $workspace AND account_id = $account AND id = $chat
            """);
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$chat", edit.Chat);
        command.Parameters.AddWithValue("$selected", edit.Selected);
        command.ExecuteNonQuery();
        if (!edit.Selected)
        {
            command.CommandText = """
                DELETE FROM live_capture_interest WHERE workspace_id = $workspace AND account_id = $account AND chat_id = $chat
                """;
            command.ExecuteNonQuery();
            return;
        }

        command.Parameters.AddWithValue("$revision", revision);
        command.CommandText = """
            INSERT INTO live_capture_interest VALUES ($workspace, $account, $chat, $revision)
            ON CONFLICT (workspace_id, account_id, chat_id) DO UPDATE SET revision = excluded.revision
            """;
        command.ExecuteNonQuery();

        var writer = new CaptureWriter(transaction, scope);
        if (!writer.Enqueue(edit.Chat, ArchiveJobKind.Backfill, FormattableString.Invariant($"chat:{edit.Chat}")))
            writer.Enqueue(edit.Chat, ArchiveJobKind.Reconciliation, FormattableString.Invariant($"chat:{edit.Chat}:revision:{revision}"));
    }

    internal TelegramLivePlan? ReadTelegramLivePlan(AccountArchive scope)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var command = CreateScopedCommand(reader, scope, """
            SELECT owner.generation, owner.policy_revision, owner.control_revision, EXISTS (
                SELECT 1 FROM live_capture_interest AS selected JOIN chats AS chat
                    ON chat.workspace_id = selected.workspace_id AND chat.account_id = selected.account_id AND chat.id = selected.chat_id
                WHERE selected.workspace_id = owner.workspace_id AND selected.account_id = owner.account_id AND chat.selected
            ), EXISTS (SELECT 1 FROM capture_policy AS policy WHERE policy.workspace_id = owner.workspace_id
                AND policy.account_id = owner.account_id AND policy.desired_revision <> policy.applied_revision),
            (SELECT json_group_array(source.peer_id ORDER BY source.peer_id) FROM live_capture_interest AS selected
                JOIN chat_source AS source ON source.workspace_id = selected.workspace_id AND source.account_id = selected.account_id
                    AND source.chat_id = selected.chat_id
                JOIN chats AS chat ON chat.workspace_id = source.workspace_id AND chat.account_id = source.account_id AND chat.id = source.chat_id
                WHERE selected.workspace_id = owner.workspace_id AND selected.account_id = owner.account_id AND chat.selected
                    AND source.peer_kind = 3)
            FROM work_account AS owner WHERE owner.workspace_id = $workspace AND owner.account_id = $account
                AND owner.source_enabled AND NOT owner.paused
            """);
        using var row = command.ExecuteReader();
        return row.Read() ? new TelegramLivePlan(new LiveCaptureAuthority(scope, row.GetInt64(0), row.GetInt64(1), row.GetInt64(2)),
            row.GetBoolean(3), row.GetBoolean(4), JsonSerializer.Deserialize<long[]>(row.GetString(5)) ?? []) : null;
    }

    internal bool TryPublishTelegramDiscovery(LiveCaptureAuthority authority, IReadOnlyList<DiscoveredTelegramChat> chats)
    {
        if (chats.Count > 64 || chats.Any(chat => chat.Name.Length == 0 || Encoding.UTF8.GetByteCount(chat.Name) > 1024))
            throw new ArgumentException("Invalid Telegram chat discovery page.", nameof(chats));

        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            if (!new CaptureWriter(transaction, authority.Scope).HasAuthority(authority))
                return false;

            bool changed = false;
            foreach (var chat in chats)
                changed |= UpsertDiscovery(transaction, authority.Scope, chat);
            if (changed)
                AppendNotification(transaction, authority.Scope, ArchiveResource.Account);
            transaction.Commit();
            return true;
        }
    }

    private static bool UpsertDiscovery(SqliteTransaction transaction, AccountArchive scope, DiscoveredTelegramChat chat)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            SELECT chat_id FROM chat_source WHERE workspace_id = $workspace AND account_id = $account
                AND peer_kind = $kind AND peer_id = $peer
            """);
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$kind", (int)chat.Peer.Kind);
        command.Parameters.AddWithValue("$peer", chat.Peer.Id);
        long? existing = command.ExecuteScalar() as long?;
        command.Parameters.AddWithValue("$name", chat.Name);
        if (existing is { } id)
        {
            command.CommandText = """
                UPDATE chats SET name = $name WHERE workspace_id = $workspace AND account_id = $account
                    AND id = $chat AND name <> $name
                """;
            command.Parameters.AddWithValue("$chat", id);
            return command.ExecuteNonQuery() != 0;
        }

        command.CommandText = """
            INSERT INTO chats (workspace_id, account_id, id, name)
            SELECT $workspace, $account, COALESCE(MAX(id), 0) + 1, $name FROM chats
            WHERE workspace_id = $workspace AND account_id = $account
            RETURNING id
            """;
        command.Parameters.AddWithValue("$chat", (long)command.ExecuteScalar()!);
        command.CommandText = "INSERT INTO chat_source VALUES ($workspace, $account, $chat, $kind, $peer)";
        command.ExecuteNonQuery();
        return true;
    }
}
