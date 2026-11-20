using System.Text.Json.Nodes;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    /// <summary>Fences credentials and work copied into a restored archive while retaining its captured data.</summary>
    internal void RequireFreshAuthorization()
    {
        lock (_writes)
        {
            using var transaction = _writer.BeginTransaction(deferred: false);
            using var command = _writer.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT authorization.workspace_id, authorization.account_id, authorization.authorization,
                    COALESCE(control.generation, 0), COALESCE(control.source_enabled, 0)
                FROM telegram_accounts AS authorization LEFT JOIN work_account AS control
                    ON control.workspace_id = authorization.workspace_id AND control.account_id = authorization.account_id
                """;
            var accounts = new List<RestoredAccount>();
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                {
                    accounts.Add(new RestoredAccount(new AccountArchive(rows.GetInt64(0), rows.GetInt64(1)),
                        rows.GetString(2), rows.GetInt64(3), rows.GetBoolean(4)));
                }
            }

            bool changed = false;
            foreach (var account in accounts)
                changed |= FenceRestoredAccount(transaction, account);

            command.CommandText = """
                UPDATE work_account SET generation = generation + 1, control_revision = control_revision + 1,
                    source_enabled = 0 WHERE source_enabled;
                """;
            changed |= command.ExecuteNonQuery() > 0;

            command.CommandText = "DELETE FROM telegram_registration";
            changed |= command.ExecuteNonQuery() > 0;
            if (changed)
            {
                command.CommandText = """
                    UPDATE work_attempt SET result = 8 WHERE result IS NULL AND job_id IN (
                        SELECT job.id FROM archive_jobs AS job JOIN work_account AS control
                            ON control.workspace_id = job.workspace_id AND control.account_id = job.account_id
                        WHERE job.status = 2 AND NOT control.source_enabled
                    );
                    UPDATE archive_jobs AS job SET status = 1, current_attempt = NULL WHERE status = 2 AND EXISTS (
                        SELECT 1 FROM work_account AS control WHERE control.workspace_id = job.workspace_id
                            AND control.account_id = job.account_id AND NOT control.source_enabled
                    );
                    UPDATE capture_live SET connection = 3;
                    UPDATE browser_streams SET epoch = lower(hex(randomblob(16))), floor = high_water;
                    """;
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    private static bool FenceRestoredAccount(Microsoft.Data.Sqlite.SqliteTransaction transaction, RestoredAccount account)
    {
        var record = JsonNode.Parse(account.Authorization)?.AsObject()
            ?? throw new InvalidDataException("The copied archive contains an invalid account record.");
        long generation = record["generation"]!.GetValue<long>();
        var phase = record["phase"]!.AsObject();
        string kind = phase["kind"]!.GetValue<string>();
        string? problem = phase["problem"]?["kind"]?.GetValue<string>();
        bool alreadyFenced = (kind == "disconnected" || kind == "interrupted" && problem == "fresh_login_required")
            && record["attempt"] is null && record["registration"] is null &&
            record["unconfirmed_login"]?.GetValue<bool>() != true &&
            generation == account.WorkGeneration && !account.SourceEnabled;
        if (alreadyFenced)
            return false;

        generation = checked(Math.Max(generation, account.WorkGeneration) + 1);
        record["generation"] = generation;
        record["attempt"] = null;
        record["registration"] = null;
        record["unconfirmed_login"] = false;
        record["phase"] = kind == "disconnected"
            ? new JsonObject { ["kind"] = "disconnected" }
            : new JsonObject
            {
                ["kind"] = "interrupted",
                ["problem"] = new JsonObject { ["kind"] = "fresh_login_required" },
            };

        using var command = CreateScopedCommand(transaction.Connection!, account.Scope, """
            UPDATE telegram_accounts SET authorization = $record WHERE workspace_id = $workspace AND account_id = $account;
            INSERT INTO work_account (workspace_id, account_id, generation, policy_revision, source_enabled, paused)
            VALUES ($workspace, $account, $generation, 0, 0, $paused)
            ON CONFLICT (workspace_id, account_id) DO UPDATE SET generation = excluded.generation, source_enabled = 0,
                paused = excluded.paused, control_revision = work_account.control_revision + 1;
            """);
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$record", record.ToJsonString());
        command.Parameters.AddWithValue("$generation", generation);
        command.Parameters.AddWithValue("$paused", record["was_paused"]!.GetValue<bool>());
        command.ExecuteNonQuery();
        return true;
    }

    private sealed record RestoredAccount(AccountArchive Scope, string Authorization, long WorkGeneration, bool SourceEnabled);
}
