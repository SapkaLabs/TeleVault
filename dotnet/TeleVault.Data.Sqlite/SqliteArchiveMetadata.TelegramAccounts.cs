using Microsoft.Data.Sqlite;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    public Guid? ReadTelegramRegistration(long workspace)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        return ReadRegistration(snapshot, workspace);
    }

    public IReadOnlyList<long> ReadTelegramWorkspaces()
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var command = reader.CreateCommand();
        command.CommandText = "SELECT DISTINCT workspace_id FROM telegram_accounts ORDER BY workspace_id";
        using var rows = command.ExecuteReader();
        var workspaces = new List<long>();
        while (rows.Read())
            workspaces.Add(rows.GetInt64(0));
        return workspaces;
    }

    public TelegramAccountSnapshot? ReadTelegramAccount(AccountArchive scope)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var command = CreateScopedCommand(reader, scope, """
            SELECT account.name, credentials.authorization FROM accounts AS account
            JOIN telegram_accounts AS credentials ON credentials.workspace_id = account.workspace_id AND credentials.account_id = account.id
            WHERE account.workspace_id = $workspace AND account.id = $account
            """);
        using var row = command.ExecuteReader();
        return row.Read() ? new TelegramAccountSnapshot(scope, row.GetString(0), TelegramAuthorizationJson.Read(row.GetString(1))) : null;
    }

    public (Guid? Registration, IReadOnlyList<TelegramAccountSnapshot> Accounts) ReadTelegramSetup(long workspace)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        Guid? registration = ReadRegistration(snapshot, workspace);
        using var command = reader.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = """
            SELECT account.id, account.name, credentials.authorization FROM accounts AS account
            JOIN telegram_accounts AS credentials ON credentials.workspace_id = account.workspace_id
                AND credentials.account_id = account.id
            WHERE account.workspace_id = $workspace ORDER BY account.id
            """;
        command.Parameters.AddWithValue("$workspace", workspace);
        var accounts = new List<TelegramAccountSnapshot>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
                accounts.Add(new TelegramAccountSnapshot(new AccountArchive(workspace, rows.GetInt64(0)),
                    rows.GetString(1), TelegramAuthorizationJson.Read(rows.GetString(2))));
        }
        snapshot.Commit();
        return (registration, accounts);
    }

    internal bool TrySaveTelegramRegistration(long workspace, Guid? expected, Guid revision)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            Guid? current = ReadRegistration(transaction, workspace);
            if (current != expected)
                return false;
            if (current == revision)
                return true;

            using var command = _writer.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$workspace", workspace);
            command.CommandText = """
                SELECT EXISTS (
                    SELECT 1 FROM telegram_accounts WHERE workspace_id = $workspace
                    AND json_extract(authorization, '$.registration') IS NOT NULL
                    AND json_extract(authorization, '$.phase.kind') <> 'disconnected'
                )
                """;
            if ((long?)command.ExecuteScalar() != 0)
                return false;

            command.Parameters.AddWithValue("$revision", revision.ToString("N"));
            command.CommandText = """
                INSERT INTO telegram_registration VALUES ($workspace, $revision)
                ON CONFLICT (workspace_id) DO UPDATE SET credential_revision = excluded.credential_revision
                """;
            command.ExecuteNonQuery();
            AppendNotification(transaction, workspace, null, ArchiveResource.Account);
            transaction.Commit();
            return true;
        }
    }

    public TelegramAccountSnapshot CreateTelegramAccount(long workspace, string name)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            using var command = _writer.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$workspace", workspace);
            command.Parameters.AddWithValue("$name", name);
            command.CommandText = """
                INSERT INTO accounts (workspace_id, id, name)
                SELECT $workspace, COALESCE(MAX(id), 0) + 1, $name FROM accounts WHERE workspace_id = $workspace
                RETURNING id
                """;
            long account = (long)command.ExecuteScalar()!;
            var scope = new AccountArchive(workspace, account);
            var authorization = TelegramAccountAuthorization.Initial;
            command.Parameters.AddWithValue("$account", account);
            command.Parameters.AddWithValue("$authorization", TelegramAuthorizationJson.Write(authorization));
            command.CommandText = "INSERT INTO telegram_accounts VALUES ($workspace, $account, $authorization)";
            command.ExecuteNonQuery();
            AppendNotification(transaction, scope, ArchiveResource.Account);
            transaction.Commit();
            return new TelegramAccountSnapshot(scope, name, authorization);
        }
    }

    public bool IsTelegramSessionCurrent(TelegramSessionOwner owner)
    {
        if (Identity != owner.Archive)
            return false;

        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        var account = ReadTelegramAuthorization(snapshot, owner.Account);
        return account is not null && account.Registration == owner.RegistrationRevision && account.Generation == owner.Generation &&
            account.Phase is not TelegramAccountPhase.Disconnected &&
            ReadRegistration(snapshot, owner.Account.WorkspaceId) == owner.RegistrationRevision;
    }

    public TelegramAccountSnapshot? TrySaveTelegramAuthorization(
        TelegramAccountSnapshot expected, TelegramAccountAuthorization proposed)
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            var current = ReadTelegramAuthorization(transaction, expected.Scope);
            if (current is null || current.Revision != expected.Authorization.Revision ||
                current.Generation != expected.Authorization.Generation || current.Attempt != expected.Authorization.Attempt ||
                proposed.Generation < current.Generation || current.TelegramUser is { } retained && proposed.TelegramUser != retained ||
                proposed.Registration is { } registration && ReadRegistration(transaction, expected.Scope.WorkspaceId) != registration ||
                proposed.Phase is TelegramAccountPhase.Connected connected &&
                    (proposed.Registration is null || proposed.TelegramUser is not > 0 || connected.Paused != proposed.WasPaused))
                return null;

            using var command = CreateScopedCommand(_writer, expected.Scope, """
                SELECT generation FROM work_account WHERE workspace_id = $workspace AND account_id = $account
                """);
            command.Transaction = transaction;
            if (command.ExecuteScalar() is long workGeneration && workGeneration > proposed.Generation)
                return null;

            if (proposed.Phase is TelegramAccountPhase.Connected && proposed.TelegramUser is { } verified &&
                HasOtherIdentityBinding(transaction, expected.Scope, verified))
            {
                proposed = proposed with
                {
                    Attempt = null,
                    TelegramUser = current.TelegramUser,
                    UnconfirmedLogin = false,
                    Phase = new TelegramAccountPhase.Revoking(new(TelegramLoginProblem.IdentityMismatch)),
                };
            }

            var saved = proposed with { Revision = checked(current.Revision + 1) };
            command.Parameters.AddWithValue("$authorization", TelegramAuthorizationJson.Write(saved));
            command.CommandText = """
                UPDATE telegram_accounts SET authorization = $authorization
                WHERE workspace_id = $workspace AND account_id = $account
                """;
            command.ExecuteNonQuery();
            ApplyTelegramWorkControl(transaction, expected.Scope, saved);
            AppendNotification(transaction, expected.Scope, ArchiveResource.Account);
            transaction.Commit();
            return expected with { Authorization = saved };
        }
    }

    private static bool HasOtherIdentityBinding(SqliteTransaction transaction, AccountArchive scope, long telegramUser)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            SELECT EXISTS (
                SELECT 1 FROM telegram_accounts
                WHERE (workspace_id <> $workspace OR account_id <> $account)
                  AND json_extract(authorization, '$.telegram_user') = $telegram_user
            )
            """);
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$telegram_user", telegramUser);
        return command.ExecuteScalar() is 1L;
    }

    private static void ApplyTelegramWorkControl(SqliteTransaction transaction, AccountArchive scope, TelegramAccountAuthorization account)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
            VALUES ($workspace, $account, $generation, 0, $enabled, $paused)
            ON CONFLICT (workspace_id, account_id) DO UPDATE SET generation = excluded.generation,
                source_enabled = excluded.source_enabled, paused = excluded.paused,
                control_revision = work_account.control_revision + 1
            WHERE work_account.generation <> excluded.generation OR work_account.source_enabled <> excluded.source_enabled
                OR work_account.paused <> excluded.paused
            """);
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$generation", account.Generation);
        command.Parameters.AddWithValue("$enabled", account.Phase is TelegramAccountPhase.Connected);
        command.Parameters.AddWithValue("$paused", account.WasPaused);
        if (command.ExecuteNonQuery() == 0)
            return;

        RequeueTelegramWork(transaction, scope);
    }

    private static void RequeueTelegramWork(SqliteTransaction transaction, AccountArchive scope)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
                SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account AND status = 2
            );
            UPDATE archive_jobs SET status = 1, current_attempt = NULL
            WHERE workspace_id = $workspace AND account_id = $account AND status = 2;
            UPDATE retained_original SET reserved = 0 WHERE reserved > 0 AND job_id IN (
                SELECT id FROM archive_jobs WHERE workspace_id = $workspace AND account_id = $account
            );
            """);
        command.Transaction = transaction;

        command.ExecuteNonQuery();
        AppendNotification(transaction, scope, ArchiveResource.Work);
    }

    private static TelegramAccountAuthorization? ReadTelegramAuthorization(SqliteTransaction transaction, AccountArchive scope)
    {
        using var command = CreateScopedCommand(transaction.Connection!, scope, """
            SELECT authorization FROM telegram_accounts WHERE workspace_id = $workspace AND account_id = $account
            """);
        command.Transaction = transaction;
        return command.ExecuteScalar() is string encoded ? TelegramAuthorizationJson.Read(encoded) : null;
    }

    private static Guid? ReadRegistration(SqliteTransaction transaction, long workspace)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT credential_revision FROM telegram_registration WHERE workspace_id = $workspace";
        command.Parameters.AddWithValue("$workspace", workspace);
        return command.ExecuteScalar() is string value ? Guid.ParseExact(value, "N") : null;
    }
}
