using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TeleVault.Worker;

namespace TeleVault.ReaderBrowserFixture;

internal static partial class Program
{
    private static async Task ServeBenchmarkAsync(ArchiveWorkerHost host, string database, BenchmarkWorkload workload,
        BenchmarkSqlTrace? sql)
    {
        var launch = await MintBenchmarkLaunchAsync(host);
        using var process = Process.GetCurrentProcess();
        using var reader = OpenBenchmarkDatabase(database, SqliteOpenMode.ReadOnly);
        while (await Console.In.ReadLineAsync() is { } command)
        {
            switch (command)
            {
                case "open":
                    launch = await MintBenchmarkLaunchAsync(host);
                    break;
                case "memory":
                    process.Refresh();
                    Console.WriteLine(FormattableString.Invariant(
                        $"TV_MEMORY {process.WorkingSet64} {process.PrivateMemorySize64} {GC.GetTotalAllocatedBytes()} {process.TotalProcessorTime.TotalMilliseconds:F3}"));
                    break;
                case "start-backfill":
                    workload.EnableBackfill();
                    Console.WriteLine("TV_BACKFILL");
                    break;
                case "start-live":
                    workload.EnableLive();
                    Console.WriteLine("TV_LIVE");
                    break;
                case "progress":
                    Console.WriteLine($"TV_PROGRESS {BackfillCount(reader)}");
                    break;
                case "pulse":
                    int id = BenchmarkSource.FirstLive + workload.LiveTarget;
                    long lastUncommitted = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    workload.SendLive();
                    using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                    {
                        while (!LiveWasCommitted(reader, id))
                        {
                            lastUncommitted = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            await Task.Delay(2, deadline.Token);
                        }
                    }
                    Console.WriteLine(
                        $"TV_COMMITTED {id - BenchmarkSource.FirstLive} {lastUncommitted} {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
                    break;
                case "exit":
                    return;
                case string phase when phase.StartsWith("sql ", StringComparison.Ordinal):
                    sql?.SetPhase(phase[4..]);
                    Console.WriteLine("TV_SQL");
                    break;
#if !MVP_BASELINE
                case string approval when approval.StartsWith("approve ", StringComparison.Ordinal):
                    bool approved = await host.TryApproveBrowserLaunchAsync(launch, command["approve ".Length..]);
                    Console.WriteLine(approved ? "TV_APPROVED" : "TV_DENIED");
                    break;
#endif
                default:
                    throw new InvalidOperationException("Unexpected benchmark command.");
            }
        }
    }

    private static long BackfillCount(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
#if MVP_BASELINE
        command.CommandText = """
            SELECT COUNT(*) FROM captured_observation AS o JOIN capture_batch AS b ON b.id = o.batch_id
            WHERE o.workspace_id = 1 AND o.account_id = 1 AND o.message_id BETWEEN $first AND $last AND b.origin = 2
            AND o.chat_id = (SELECT chat_id FROM chat_source WHERE workspace_id = 1 AND account_id = 1
                AND peer_kind = 2 AND peer_id = $peer)
            """;
#else
        command.CommandText = """
            SELECT COUNT(*) FROM CurrentConversation AS c JOIN MessageObservationRow AS o
                ON o.WorkspaceId = c.WorkspaceId AND o.AccountId = c.AccountId AND o.Id = c.ObservationId
            JOIN CaptureBatch AS b ON b.WorkspaceId = o.WorkspaceId AND b.AccountId = o.AccountId AND b.Id = o.BatchId
            WHERE c.WorkspaceId = 1 AND c.AccountId = 1 AND c.SourceId BETWEEN $first AND $last AND b.Origin = 2
            AND c.PeerId = (SELECT Id FROM Peer WHERE WorkspaceId = 1 AND AccountId = 1 AND Kind = 2 AND SourceId = $peer)
            """;
#endif
        command.Parameters.AddWithValue("$first", BenchmarkSource.HistoryUpperBound - BenchmarkSource.HistoryCount + 1);
        command.Parameters.AddWithValue("$last", BenchmarkSource.HistoryUpperBound);
        command.Parameters.AddWithValue("$peer", BenchmarkSource.PeerId);
        return (long)command.ExecuteScalar()!;
    }

    private static bool LiveWasCommitted(SqliteConnection connection, int id)
    {
        using var command = connection.CreateCommand();
#if MVP_BASELINE
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM captured_observation WHERE workspace_id = 1 AND account_id = 2 AND message_id = $id
                AND chat_id = (SELECT chat_id FROM chat_source WHERE workspace_id = 1 AND account_id = 2
                    AND peer_kind = 2 AND peer_id = $peer))
            """;
#else
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM CurrentConversation WHERE WorkspaceId = 1 AND AccountId = 2 AND SourceId = $id
                AND PeerId = (SELECT Id FROM Peer WHERE WorkspaceId = 1 AND AccountId = 2 AND Kind = 2 AND SourceId = $peer))
            """;
#endif
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$peer", BenchmarkSource.PeerId);
        return (long)command.ExecuteScalar()! == 1;
    }

    private static async Task<Uri> MintBenchmarkLaunchAsync(ArchiveWorkerHost host)
    {
        var launch = await host.MintBrowserLaunchAsync() ?? throw new InvalidOperationException("The synthetic reader did not start.");
        Console.WriteLine("TV_READER " + JsonSerializer.Serialize(new { url = launch.AbsoluteUri }));
        return launch;
    }
}
