using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TeleVault.Worker;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    private sealed record ArchiveSize(int Workspaces, int ChatsPerAccount, int MessagesPerChat)
    {
        public int Accounts => Workspaces * 2;
        public int Chats => Accounts * ChatsPerAccount;
        public int Messages => Chats * MessagesPerChat;
    }

    private static async Task<int> RunBenchmarkAsync(string[] args)
    {
        if (args is [string operation, string assets, string root, string sizeName] &&
            operation is "prepare" or "serve" && sizeName is "desktop" or "scale" &&
            File.Exists(Path.Combine(assets, "index.html")))
        {
            var size = sizeName == "desktop" ? new ArchiveSize(1, 20, 2500) : new ArchiveSize(5, 100, 10000);
            string profileRoot = Path.Combine(Path.GetFullPath(root), "profile");
#if MVP_BASELINE
            string archive = Path.Combine(Path.GetFullPath(root), "archive");
#else
            string archive = Path.Combine(profileRoot, "database");
#endif
            if (operation == "prepare")
            {
                if (Directory.Exists(root) || File.Exists(root))
                    throw new IOException("Choose a new benchmark directory.");
                Directory.CreateDirectory(root);
                await using (var initializer = OpenBenchmarkHost(assets, profileRoot, archive))
                {
                    await initializer.StartAsync();
                    await initializer.StopAsync();
                }
                Seed(archive, size);
                return 0;
            }

            if (!File.Exists(Path.Combine(archive, "archive.sqlite3")))
                throw new IOException("Prepare the benchmark archive first.");
            var workload = new BenchmarkWorkload();
            using var sql = BenchmarkSqlTrace.Start();
            await using var host = OpenBenchmarkHost(assets, profileRoot, null, workload);
            try
            {
                await host.StartAsync();
                await ServeBenchmarkAsync(host, Path.Combine(archive, "archive.sqlite3"), workload, sql);
            }
            finally
            {
                workload.End();
            }
            return 0;
        }

        Console.Error.WriteLine("Use benchmark prepare|serve <reader-assets> <scratch-root> desktop|scale.");
        return 2;
    }

    private static ArchiveWorkerHost OpenBenchmarkHost(string assets, string profileRoot, string? archive,
        BenchmarkWorkload? workload = null)
    {
#if MVP_BASELINE
        var profile = new WindowsArchiveProfile(profileRoot);
#else
        var profile = new LocalArchive(profileRoot, new TeleVault.Platform.Windows.DpapiSecretProtector(),
            new TeleVault.Platform.Windows.WindowsArchiveFiles(), new TeleVault.Platform.Windows.WindowsArchiveWriterLease());
#endif
        return new(services =>
        {
#if MVP_BASELINE
            profile.RegisterArchive(services, archive);
#else
            profile.RegisterArchive(services);
#endif
            if (workload is not null)
            {
                services.RemoveAll<TelegramAccounts>();
                services.AddSingleton(provider =>
                {
#if MVP_BASELINE
                    var mounted = provider.GetRequiredService<WindowsArchiveProfile.MountedArchive>();
#else
                    var mounted = provider.GetRequiredService<LocalArchive.MountedArchive>();
#endif
                    return new TelegramAccounts(mounted.Metadata, (owner, _) => new BenchmarkSource(owner.Account.AccountId, workload),
                        media: new ArchiveMediaDownloader(mounted.Metadata, mounted.BinaryStore));
                });
            }
            profile.RegisterBrowser(services, assets);
        });
    }

    private static SqliteConnection OpenBenchmarkDatabase(string database, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = mode, Pooling = false, ForeignKeys = true,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void Seed(string archive, ArchiveSize size)
    {
        using var connection = OpenBenchmarkDatabase(Path.Combine(archive, "archive.sqlite3"), SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA synchronous = FULL;
            CREATE TEMP TABLE seed(n INTEGER PRIMARY KEY, body TEXT NOT NULL);
            WITH RECURSIVE ids(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM ids WHERE n < $messages)
            INSERT INTO seed SELECT n,
                printf('Synthetic message %06d %s', n, CASE WHEN n % 101 = 0 THEN 'cobalt' ELSE 'paper' END)
            FROM ids;
            """;
        command.Parameters.AddWithValue("$messages", size.MessagesPerChat);
        command.ExecuteNonQuery();
        command.Parameters.Clear();

        for (int workspace = 1; workspace <= size.Workspaces; workspace++)
        {
            for (int slot = 0; slot < 2; slot++)
            {
                long account = (workspace - 1) * 2 + slot + 1;
                string name = slot == 0 ? "Fixture A" : "Fixture B";
                RunSeedTransaction(connection, SeedAccount, ("$workspace", workspace), ("$account", account),
                    ("$name", name), ("$initial", InitialSession));

                for (int chat = 1; chat <= size.ChatsPerAccount; chat++)
                {
                    long peer = 100_000 + chat;
                    long first = ((account - 1) * size.ChatsPerAccount + chat - 1) * size.MessagesPerChat;
                    RunSeedTransaction(connection, SeedChat, ("$workspace", workspace), ("$account", account),
                        ("$chat", peer), ("$searchId", 1000 + (account - 1) * size.ChatsPerAccount + chat),
                        ("$name", $"Benchmark chat {chat:000}"), ("$first", first));
                }
                Console.WriteLine($"TV_SEEDED_ACCOUNT {account}/{size.Accounts}");
            }
        }

        RunSeedTransaction(connection, SeedFinalize, ("$last", size.Messages + 200_000));
        command.CommandText = $"SELECT {Counts}";
        using (var counts = command.ExecuteReader())
        {
            if (!counts.Read() || counts.GetInt32(0) != size.Workspaces || counts.GetInt32(1) != size.Accounts ||
                counts.GetInt32(2) != size.Chats || counts.GetInt32(3) != size.Messages || counts.GetInt32(4) != size.Messages)
                throw new InvalidDataException("The benchmark dimensions or search projection do not match the fixture.");
        }
        command.CommandText = "PRAGMA foreign_key_check";
        using (var errors = command.ExecuteReader())
        {
            if (errors.Read())
                throw new InvalidDataException("The benchmark archive has a broken reference.");
        }
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        command.ExecuteNonQuery();
        Console.WriteLine($"TV_SEEDED {size.Workspaces} {size.Accounts} {size.Chats} {size.Messages}");
    }

    private static void RunSeedTransaction(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

#if MVP_BASELINE
    private const string SeedAccount = """
        INSERT OR IGNORE INTO workspaces(id) VALUES ($workspace);
        INSERT INTO accounts(workspace_id, id, name) VALUES ($workspace, $account, $name);
        INSERT INTO telegram_accounts(workspace_id, account_id, authorization) VALUES ($workspace, $account, $initial);
        INSERT INTO capture_policy(workspace_id, account_id) VALUES ($workspace, $account);
        """;

    private static string InitialSession => TelegramAuthorizationJson.Write(TelegramAccountAuthorization.Initial);

    private const string SeedChat = """
        INSERT INTO chats(workspace_id, account_id, id, name, selected) VALUES ($workspace, $account, $chat, $name, 1);
        INSERT INTO chat_source VALUES ($workspace, $account, $chat, 2, $chat);
        INSERT INTO capture_batch(id, workspace_id, account_id, origin, generation, policy_revision, observed_at, delivery)
        SELECT $first + n, $workspace, $account, 2, 0, 0, 86400, randomblob(16) FROM seed WHERE (n - 1) % 50 = 0;
        INSERT INTO capture_input(workspace_id, account_id, batch_id, ordinal, outcome, peer_kind, peer_id, message_id)
        SELECT $workspace, $account, $first + (n - 1) / 50 * 50 + 1, (n - 1) % 50, 1, 2, $chat, n FROM seed;
        INSERT INTO captured_observation(id, workspace_id, account_id, chat_id, message_id, batch_id, ordinal,
            disposition, deleted, body, sent_at, source_identity)
        SELECT $first + n, $workspace, $account, $chat, n, $first + (n - 1) / 50 * 50 + 1,
            (n - 1) % 50, 1, 0, body, 86400 + n, CAST(n AS BLOB) FROM seed;
        INSERT INTO current_message
        SELECT $workspace, $account, $chat, n, $first + n FROM seed;
        """;

    private const string SeedFinalize = "INSERT INTO reader_preferences(workspace_id, last_account, last_chat) VALUES (1, 1, 100001);";
    private const string Counts = """
        (SELECT COUNT(*) FROM workspaces), (SELECT COUNT(*) FROM accounts), (SELECT COUNT(*) FROM chats),
        (SELECT COUNT(*) FROM captured_observation), (SELECT COUNT(*) FROM reader_documents)
        """;
#else
    private const string SeedAccount = """
        INSERT OR IGNORE INTO Workspace(Id) VALUES ($workspace);
        INSERT OR IGNORE INTO WorkspaceMembership(WorkspaceId, UserId, Role, Active, Revision) VALUES ($workspace, 1, 1, 1, 0);
        INSERT OR IGNORE INTO BrowserStream(WorkspaceId, Epoch, Floor, HighWater)
        VALUES ($workspace, printf('00000000-0000-0000-0000-%012d', $workspace), 0, 0);
        INSERT INTO TelegramAccount(WorkspaceId, AccountId, Name, SortName) VALUES ($workspace, $account, $name, lower($name));
        INSERT INTO TelegramSession(WorkspaceId, AccountId, Generation, Revision, WasPaused, UnconfirmedLogin, Phase)
        VALUES ($workspace, $account, 0, 0, 0, 0, $initial);
        INSERT INTO TelegramAccountGrant(WorkspaceId, AccountId, UserId) VALUES ($workspace, $account, 1);
        INSERT INTO AccountControl(WorkspaceId, AccountId, Generation, Revision, PolicyRevision, SourceEnabled, Paused)
        VALUES ($workspace, $account, 0, 0, 0, 0, 0);
        INSERT INTO CapturePolicy(WorkspaceId, AccountId, Desired, Applied) VALUES ($workspace, $account, 0, 0);
        """;

    private static string InitialSession => TelegramAuthorizationJson.WritePhase(TelegramAccountAuthorization.Initial.Phase).GetRawText();

    private const string SeedChat = """
        INSERT INTO Peer(WorkspaceId, AccountId, Id, SearchId, Kind, SourceId, Name, SortName, Selected)
        VALUES ($workspace, $account, $chat, $searchId, 2, $chat, $name, lower($name), 1);
        INSERT INTO CaptureBatch(WorkspaceId, AccountId, Id, Delivery, Generation, PolicyRevision, ControlRevision, Origin, ObservedAt)
        SELECT $workspace, $account, $first + n, printf('00000000-0000-0000-0000-%012d', $first + n),
            0, 0, 0, 2, 86400 FROM seed WHERE (n - 1) % 50 = 0;
        INSERT INTO CaptureInputRow(WorkspaceId, AccountId, BatchId, Ordinal, Outcome, PeerKind, SourcePeerId, SourceMessageId)
        SELECT $workspace, $account, $first + (n - 1) / 50 * 50 + 1, (n - 1) % 50, 1, 2, $chat, n FROM seed;
        INSERT INTO Message(WorkspaceId, AccountId, Id, PeerId, SourceId)
        SELECT $workspace, $account, $first + n, $chat, n FROM seed;
        INSERT INTO MessageObservationRow(WorkspaceId, AccountId, Id, MessageId, BatchId, Ordinal,
            Disposition, SourceIdentity, Deleted, Body, SentAt)
        SELECT $workspace, $account, $first + n, $first + n, $first + (n - 1) / 50 * 50 + 1,
            (n - 1) % 50, 1, CAST(n AS BLOB), 0, body, 86400 + n FROM seed;
        INSERT INTO CurrentConversation(WorkspaceId, AccountId, MessageId, PeerId, SourceId, ObservationId, SentAt)
        SELECT $workspace, $account, $first + n, $chat, n, $first + n, 86400 + n FROM seed;
        INSERT INTO SearchDocument(Id, WorkspaceId, AccountId, PeerId, MessageId, SourceId, ObservationId, Body, Deleted, SentAt)
        SELECT $first + n, $workspace, $account, $chat, $first + n, n, $first + n, body, 0, 86400 + n FROM seed;
        """;

    private const string SeedFinalize = """
        UPDATE ArchiveStore SET LastId = $last;
        INSERT INTO ReaderSettings(WorkspaceId, UserId, AccountId, PeerId, Theme, Revision) VALUES (1, 1, 1, 100001, 1, 0);
        """;
    private const string Counts = """
        (SELECT COUNT(*) FROM Workspace), (SELECT COUNT(*) FROM TelegramAccount), (SELECT COUNT(*) FROM Peer),
        (SELECT COUNT(*) FROM MessageObservationRow), (SELECT COUNT(*) FROM SearchDocument)
        """;
#endif
}
