namespace TeleVault.Worker.Storage;

internal sealed partial class SqliteArchiveMetadata
{
    private const string ReaderOriginalSource = """
        FROM retained_original AS original
        JOIN captured_media AS media ON media.id = original.media_id
        JOIN captured_observation AS observation ON observation.id = media.observation_id
        """;
    private const string ReaderOriginalScope = """
        original.media_id = $media AND original.phase = 5 AND NOT original.damaged
        AND observation.workspace_id = $workspace AND observation.account_id = $account
        """;

    internal ReaderOriginal? ReadReaderOriginal(AccountArchive scope, MediaRevisionId revision) => ReadReaderPage(snapshot =>
    {
        using var command = ReaderCommand(snapshot, $"""
            SELECT original.object_key, original.received, original.manifest, original.safe_type, media.filename
            {ReaderOriginalSource}
            WHERE {ReaderOriginalScope}
            """, ("$media", revision.Value), ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId));
        using var row = command.ExecuteReader();
        return row.Read() ? new ReaderOriginal(new MediaObjectKey(row.GetString(0)), row.GetInt64(1), ReadBytes(row, 2),
            row.IsDBNull(3) ? null : (OriginalPreviewType)row.GetInt32(3), ReaderText(row, 4)) : null;
    });

    internal MediaChunk ReadReaderOriginalChunk(AccountArchive scope, MediaRevisionId revision, ReaderOriginal original, long offset) =>
        ReadReaderPage(snapshot =>
        {
            using var command = ReaderCommand(snapshot, $"""
                SELECT chunk.offset, chunk.len, chunk.digest
                {ReaderOriginalSource}
                JOIN retained_chunk AS chunk ON chunk.media_id = original.media_id
                WHERE {ReaderOriginalScope}
                    AND original.object_key = $key AND original.manifest = $manifest AND chunk.offset <= $offset
                ORDER BY chunk.offset DESC LIMIT 1
                """, ("$media", revision.Value), ("$workspace", scope.WorkspaceId), ("$account", scope.AccountId),
                ("$key", original.Key.Value), ("$manifest", original.Digest.ToArray()), ("$offset", offset));
            using var row = command.ExecuteReader();
            if (!row.Read())
                throw new InvalidDataException("The original's expected chunk is missing.");
            long start = row.GetInt64(0);
            int length = row.GetInt32(1);
            if (length > original.Length - start || offset - start >= length)
                throw new InvalidDataException("The original's expected chunk does not cover the requested range.");
            return new MediaChunk(start, length, ReadBytes(row, 2));
        });
}
