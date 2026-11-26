using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private static Dictionary<ReaderAnchor, ReaderReactionSnapshot> LatestReactions(ArchiveDbContext db, AccountArchive scope,
        List<ReaderMessage> rows) => ReadReactionHeads(db, scope, rows.Select(row => row.Anchor).Distinct().ToArray())
        .ToDictionary(row => new ReaderAnchor(row.Peer, row.Message), row =>
            new ReaderReactionSnapshot(new(row.Batch, row.Ordinal), row.ObservedAt, row.Provenance,
                ArchiveReactionSet.FromArchiveJson(row.Counts), row.Earlier));

    private static ReactionHead[] ReadReactionHeads(ArchiveDbContext db, AccountArchive scope, IReadOnlyCollection<ReaderAnchor> anchors)
    {
        if (anchors.Count == 0)
            return [];
        var keys = JsonSerializer.Serialize(anchors.Select(key => new[] { key.Chat, key.Message }));
        // Each exact chat/message pair uses the same descending key lookup as a history cursor.
        return db.Database.SqlQuery<ReactionHead>($"""
            SELECT state.PeerId AS Peer, state.SourceId AS Message, state.BatchId AS Batch,
                state.Ordinal, state.Counts, state.Earlier, batch.ObservedAt, batch.Origin AS Provenance
            FROM json_each({keys}) AS requested
            JOIN ArchivedReactionSnapshot AS state
                ON state.WorkspaceId = {scope.WorkspaceId} AND state.AccountId = {scope.AccountId}
                AND state.PeerId = json_extract(requested.value, '$[0]') AND state.SourceId = json_extract(requested.value, '$[1]')
                AND (state.BatchId, state.Ordinal) = (
                    SELECT prior.BatchId, prior.Ordinal FROM ArchivedReactionSnapshot AS prior
                    WHERE prior.WorkspaceId = {scope.WorkspaceId} AND prior.AccountId = {scope.AccountId}
                        AND prior.PeerId = json_extract(requested.value, '$[0]') AND prior.SourceId = json_extract(requested.value, '$[1]')
                    ORDER BY prior.BatchId DESC, prior.Ordinal DESC LIMIT 1)
            JOIN CaptureBatch AS batch ON batch.WorkspaceId = state.WorkspaceId AND batch.AccountId = state.AccountId AND batch.Id = state.BatchId
            """).ToArray();
    }

    private sealed record ReactionHead(long Peer, long Message, long Batch, int Ordinal, string Counts, bool Earlier, long ObservedAt,
        ReaderProvenance Provenance);

    public ReaderReactionHistory ReadReaderReactionHistory(AccountArchive scope, ReaderAnchor anchor, ReaderReactionCursor? after)
    {
        const int pageSize = 20;
        if (anchor.Message <= 0 || after is { Batch: <= 0 } or { Ordinal: < 0 })
            throw new ArgumentException("Invalid reaction history position.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, anchor.Chat);
            var chat = new PeerId(anchor.Chat);
            var message = new SourceMessageId(anchor.Message);
            if (!db.InAccount<Message>(scope).Any(row => row.PeerId == chat && row.SourceId == message))
                throw MissingTarget();

            var query = db.InAccount<ArchivedReactionSnapshot>(scope).Where(row => row.PeerId == chat && row.SourceId == message);
            if (after is { } start)
            {
                var batch = new CaptureBatchId(start.Batch);
                query = query.Where(row => row.BatchId < batch || row.BatchId == batch && row.Ordinal < start.Ordinal);
            }
            var items = query.OrderByDescending(row => row.BatchId).ThenByDescending(row => row.Ordinal).Take(pageSize + 1)
                .Select(row => new { row.BatchId, row.Ordinal, row.Batch.ObservedAt, row.Batch.Origin, row.Counts, row.Earlier })
                .AsEnumerable().Select(row => new ReaderReactionSnapshot(new(row.BatchId.Value, row.Ordinal), row.ObservedAt, row.Origin,
                    ArchiveReactionSet.FromArchiveJson(row.Counts), row.Earlier))
                .ToArray();
            var page = items.Take(pageSize).ToArray();
            return new ReaderReactionHistory(page, items.Length > pageSize ? items[pageSize - 1].Cursor : null,
                ReadCustomEmoji(db, scope, page.SelectMany(EmojiInReactions)));
        });
    }
}
