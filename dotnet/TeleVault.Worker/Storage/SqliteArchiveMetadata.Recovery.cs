using System.Collections.Immutable;
using Microsoft.Data.Sqlite;

namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    internal static void VerifyOfflineSnapshot(string root, ArchiveIdentity identity, Func<IBinaryStore> openStore)
    {
        string directory = Path.GetFullPath(root);
        EnsureSafeDirectory(directory);
        string marker = Path.Combine(directory, "store.id");
        string database = Path.Combine(directory, "archive.sqlite3");
        if (!ValidateRegularFile(marker) || !ValidateRegularFile(database) || ReadIdentity(marker) != identity)
            throw new InvalidDataException("The recovery snapshot has the wrong archive identity.");

        using var reader = OpenConnection(database, SqliteOpenMode.ReadOnly, immutable: !ValidateSidecars(database));
        long schema = ReadSchema(reader, identity, allowEmpty: false);
        if (Scalar(reader, "PRAGMA integrity_check(1)") is not "ok")
            throw new InvalidDataException("SQLite reported that the recovery snapshot is damaged.");

        using (var constraints = reader.CreateCommand())
        {
            constraints.CommandText = "PRAGMA foreign_key_check";
            using var failures = constraints.ExecuteReader();
            if (failures.Read())
                throw new InvalidDataException("The recovery snapshot contains a broken archive reference.");
        }

        if (schema < 6)
            return;

        IBinaryStore? store = (long)Scalar(reader, "SELECT EXISTS(SELECT 1 FROM media_store_state WHERE id = 1)") == 1
            ? openStore() : null;
        using var command = reader.CreateCommand();
        command.CommandText = """
            SELECT media_id, object_key, phase, received, manifest, damaged FROM retained_original ORDER BY media_id
            """;
        using var originals = command.ExecuteReader();
        using var readChunks = reader.CreateCommand();
        readChunks.CommandText = """
            SELECT offset, len, digest FROM retained_chunk WHERE media_id = $media ORDER BY offset
            """;
        var media = readChunks.Parameters.Add("$media", SqliteType.Integer);
        while (originals.Read())
        {
            if (originals.GetBoolean(5))
                throw new InvalidDataException("An original is marked damaged and must be repaired before recovery.");

            var phase = (MediaRecoveryPhase)originals.GetInt32(2);
            if (!Enum.IsDefined(phase))
                throw new InvalidDataException("An original has an unsupported recovery phase.");

            media.Value = originals.GetInt64(0);
            var chunks = ImmutableArray.CreateBuilder<MediaChunk>();
            using (var rows = readChunks.ExecuteReader())
            {
                while (rows.Read())
                    chunks.Add(new MediaChunk(rows.GetInt64(0), rows.GetInt32(1), ReadBytes(rows, 2)));
            }

            var manifest = new MediaManifest(new MediaObjectKey(originals.GetString(1)), originals.GetInt64(3), chunks.ToImmutable());
            if (!manifest.Digest.AsSpan().SequenceEqual(originals.GetFieldValue<byte[]>(4)))
                throw new InvalidDataException("A recovery media manifest does not match its chunk records.");

            store ??= openStore();
            store.VerifyRecovery(manifest, phase);
        }
    }
}
