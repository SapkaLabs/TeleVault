using System.Collections.Immutable;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    public MediaManifest? FindAvailableOriginal(AccountArchive scope, MediaRevisionId revision)
    {
        using var reader = OpenConnection(_writer.DataSource, SqliteOpenMode.ReadOnly);
        using var snapshot = reader.BeginTransaction(deferred: true);
        using var command = reader.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = """
            SELECT transfer.object_key, transfer.received, transfer.manifest
            FROM retained_original AS transfer
            JOIN captured_media AS media ON media.id = transfer.media_id
            JOIN captured_observation AS observation ON observation.id = media.observation_id
            WHERE transfer.media_id = $media AND transfer.phase = 5 AND NOT transfer.damaged
                AND observation.workspace_id = $workspace AND observation.account_id = $account
            """;
        command.Parameters.AddWithValue("$media", revision.Value);
        command.Parameters.AddWithValue("$workspace", scope.WorkspaceId);
        command.Parameters.AddWithValue("$account", scope.AccountId);

        MediaObjectKey key;
        long length;
        byte[] expectedDigest;
        using (var row = command.ExecuteReader())
        {
            if (!row.Read())
                return null;

            key = new MediaObjectKey(row.GetString(0));
            length = row.GetInt64(1);
            expectedDigest = row.GetFieldValue<byte[]>(2);
        }

        command.Parameters.Clear();
        command.Parameters.AddWithValue("$media", revision.Value);
        command.CommandText = """
            SELECT offset, len, digest FROM retained_chunk WHERE media_id = $media ORDER BY offset
            """;
        var chunks = ImmutableArray.CreateBuilder<MediaChunk>();
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                chunks.Add(new MediaChunk(
                    rows.GetInt64(0), rows.GetInt32(1), ImmutableArray.Create(rows.GetFieldValue<byte[]>(2))));
            }
        }

        var manifest = new MediaManifest(key, length, chunks.ToImmutable());
        if (!manifest.Digest.AsSpan().SequenceEqual(expectedDigest))
            throw new InvalidDataException("The archived media manifest checksum does not match its chunk records.");

        return manifest;
    }
}
