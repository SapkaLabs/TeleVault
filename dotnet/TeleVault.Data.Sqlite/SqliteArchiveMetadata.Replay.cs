using System.Collections.Immutable;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    private const int ReplayRetentionCount = 10_000;
    private const int ReplayRetentionSeconds = 24 * 60 * 60;
    internal const int SubscriberEventLimit = ArchiveStorageFacts.SubscriberEventLimit;

    public ArchiveReplay ReadArchiveReplay(long workspace, ArchiveCursor after)
    {
        if (!after.IsWellFormed)
            return new ArchiveReplay.Rejected(ReplayRejection.Malformed);
        if (after.Archive != Identity.Value || after.Workspace != workspace)
            return new ArchiveReplay.Rejected(ReplayRejection.Foreign);

        // Advance the durable floor before evaluating the cursor, including when all writers are idle.
        MaintainBrowserReplay(workspace);

        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        var stream = ReadBrowserStream(snapshot, workspace);
        if (after.Epoch != stream.Epoch || after.Sequence < stream.Floor)
            return new ArchiveReplay.Rejected(ReplayRejection.Expired);
        if (after.Sequence > stream.HighWater)
            return new ArchiveReplay.Rejected(ReplayRejection.Future);

        using var command = reader.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = """
            SELECT id, account_id, resource FROM browser_notifications
            WHERE workspace_id = $workspace AND id > $after ORDER BY id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$workspace", workspace);
        command.Parameters.AddWithValue("$after", after.Sequence);
        command.Parameters.AddWithValue("$limit", SubscriberEventLimit + 1);
        using var rows = command.ExecuteReader();
        var events = ImmutableArray.CreateBuilder<ArchiveNotification>();
        while (rows.Read())
        {
            if (events.Count == SubscriberEventLimit)
                return new ArchiveReplay.Rejected(ReplayRejection.SlowReader);
            var resource = (ArchiveResource)rows.GetInt32(2);
            if (!Enum.IsDefined(resource))
                throw new InvalidDataException("The archive notification has an unknown resource.");
            long? account = rows.IsDBNull(1) ? null : rows.GetInt64(1);
            if (account is <= 0)
                throw new InvalidDataException("The archive notification has an invalid account.");
            events.Add(new ArchiveNotification(1, after with { Sequence = rows.GetInt64(0) }, account, resource));
        }
        return new ArchiveReplay.Available(events.ToImmutable());
    }

    public void MaintainBrowserReplay(long workspace)
    {
        lock (_writes)
        {
            using var maintenance = _writer.BeginTransaction(deferred: false);
            PruneBrowserNotifications(maintenance, workspace);
            maintenance.Commit();
        }
    }

    internal ArchiveCursor ReadArchiveCursor(long workspace)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        return ReadArchiveCursor(snapshot, workspace);
    }

    // Reader queries use this overload inside the same SQLite snapshot as the selected view.
    private ArchiveCursor ReadArchiveCursor(SqliteTransaction snapshot, long workspace)
    {
        var stream = ReadBrowserStream(snapshot, workspace);
        return new ArchiveCursor(Identity.Value, stream.Epoch, workspace, stream.HighWater);
    }

    private static BrowserStream ReadBrowserStream(SqliteTransaction snapshot, long workspace)
    {
        using var command = snapshot.Connection!.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = "SELECT epoch, floor, high_water FROM browser_streams WHERE workspace_id = $workspace";
        command.Parameters.AddWithValue("$workspace", workspace);
        using var row = command.ExecuteReader();
        if (!row.Read())
            throw new KeyNotFoundException("The archive workspace browser stream was not found.");
        return new BrowserStream(row.GetString(0), row.GetInt64(1), row.GetInt64(2));
    }

    private static void PruneBrowserNotifications(SqliteTransaction transaction, long workspace)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$workspace", workspace);
        command.Parameters.AddWithValue("$age", ReplayRetentionSeconds);
        command.Parameters.AddWithValue("$count", ReplayRetentionCount);
        // Only fixed-width identifiers, integers and a resource enum enter an envelope.
        // At this count limit even 512 serialized bytes per envelope stay below the 16 MiB retention cap.
        command.CommandText = """
            SELECT max(
                COALESCE((SELECT max(id) FROM browser_notifications
                    WHERE workspace_id = $workspace AND committed_at <= unixepoch() - $age), 0),
                COALESCE((SELECT id FROM browser_notifications WHERE workspace_id = $workspace
                    ORDER BY id DESC LIMIT 1 OFFSET $count), 0)
            )
            """;
        long floor = (long)command.ExecuteScalar()!;
        if (floor <= 0)
            return;

        command.Parameters.AddWithValue("$floor", floor);
        command.CommandText = """
            DELETE FROM browser_notifications WHERE workspace_id = $workspace AND id <= $floor;
            UPDATE browser_streams SET floor = max(floor, $floor) WHERE workspace_id = $workspace;
            """;
        command.ExecuteNonQuery();
    }

    private sealed record BrowserStream(string Epoch, long Floor, long HighWater);
}
