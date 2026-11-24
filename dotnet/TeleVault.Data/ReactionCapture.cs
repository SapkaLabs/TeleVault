using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class ReactionCapture
{
    private readonly ArchiveDbContext _db;
    private readonly CaptureBatch _batch;
    private readonly Dictionary<ReaderAnchor, string> _previous;

    internal ReactionCapture(ArchiveDbContext db, CaptureBatch batch, Dictionary<ReaderAnchor, string> previous)
    {
        _db = db;
        _batch = batch;
        _previous = previous;
    }

    internal bool Record(PeerId peer, int message, ArchiveReactionSet set, int ordinal)
    {
        var key = new ReaderAnchor(peer.Value, message);
        bool earlier = _previous.TryGetValue(key, out var previous);
        string counts = set.ToArchiveJson();
        if (counts == previous)
            return false;

        _db.Add(new ArchivedReactionSnapshot
        {
            WorkspaceId = _batch.WorkspaceId, AccountId = _batch.AccountId, PeerId = peer, SourceId = new(message),
            BatchId = _batch.Id, Ordinal = ordinal, Counts = counts, Earlier = earlier,
        });
        _previous[key] = counts;
        return true;
    }
}
