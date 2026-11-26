using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class ForumCapture(ArchiveDbContext db, AccountArchive scope, CaptureBatch batch, PeerId[] peers)
{
    private readonly Dictionary<(PeerId Peer, int Topic), ArchivedForumTopic> _heads = LoadHeads(db, scope, peers);

    internal bool Record(Peer peer, CaptureInput input)
    {
        switch (input)
        {
            case ForumTopicObservation catalog:
                bool live = batch.Origin == ReaderProvenance.Live;
                if (live || peer.TelegramForum is null)
                    peer.TelegramForum = true;
                return Save(peer.Id, catalog.Topic, authoritative: live);
            case ForumPinOrder order:
                peer.TelegramForum = true;
                var pinned = order.Pinned.ToHashSet();
                var removed = _heads.Where(entry => entry.Key.Peer == peer.Id && entry.Value.Pinned == true &&
                    !pinned.Contains(entry.Key.Topic)).Select(entry => entry.Key.Topic).ToArray();
                bool changed = false;
                foreach (int id in removed)
                    changed |= Save(peer.Id, new(id, Pinned: false), authoritative: true);
                foreach (int id in pinned)
                    changed |= Save(peer.Id, new(id, Pinned: true), authoritative: true);
                return changed;
            case MessageObservation { State: PresentMessage { TopicDetails: { } facts } }:
                return Save(peer.Id, facts, authoritative: batch.Origin == ReaderProvenance.Live);
            default:
                return false;
        }
    }

    private bool Save(PeerId peer, CapturedForumTopic supplied, bool authoritative)
    {
        var key = (peer, supplied.Id);
        _heads.TryGetValue(key, out var head);
        var prior = head is null ? new CapturedForumTopic(supplied.Id)
            : new CapturedForumTopic(head.Topic, head.Title, head.IconColor, head.Emoji, head.Closed, head.Pinned);
        T? Combine<T>(T? next, T? existing) where T : struct => authoritative ? next ?? existing : existing ?? next;
        var updated = new CapturedForumTopic(supplied.Id, authoritative ? supplied.Title ?? prior.Title : prior.Title ?? supplied.Title,
            Combine(supplied.IconColor, prior.IconColor), Combine(supplied.Emoji, prior.Emoji), Combine(supplied.Closed, prior.Closed),
            Combine(supplied.Pinned, prior.Pinned));
        if (head is not null && updated == prior)
            return false;
        _heads[key] = db.Add(new ArchivedForumTopic
        {
            WorkspaceId = batch.WorkspaceId, AccountId = batch.AccountId, Id = db.AllocateId(), PeerId = peer, Topic = updated.Id,
            BatchId = batch.Id, Title = updated.Title, IconColor = updated.IconColor, Emoji = updated.Emoji,
            Closed = updated.Closed, Pinned = updated.Pinned,
        }).Entity;
        return true;
    }

    private static Dictionary<(PeerId Peer, int Topic), ArchivedForumTopic> LoadHeads(ArchiveDbContext db, AccountArchive scope, PeerId[] peers)
    {
        var rows = db.InAccount<ArchivedForumTopic>(scope).Where(row => peers.Contains(row.PeerId));
        return rows.Where(row => !rows.Any(next => next.PeerId == row.PeerId && next.Topic == row.Topic && next.Id > row.Id))
            .ToDictionary(row => (row.PeerId, row.Topic));
    }
}
