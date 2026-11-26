using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderPinPage ReadPins(AccountArchive scope, long chat, bool current, long? before, int? topic)
    {
        const int size = 20;
        if (before is <= 0)
            throw new ArgumentException("Invalid pinned message cursor.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var peer = new PeerId(chat);
            var selectedTopic = ResolveTopic(db, scope, chat, topic);
            var messages = InTopic(db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer), chat, selectedTopic);
            var forums = ReaderForums(db, scope);
            var pins = db.InAccount<ArchivedPin>(scope).Where(row => row.PeerId == peer);
            var documents = db.InAccount<SearchDocument>(scope).Where(row => row.PeerId == peer);
            var observations = db.InAccount<MessageObservationRow>(scope);
            var media = ReaderAttachments(db, scope);
            var history = from pin in pins
                          where pin.Pinned && pin.Changed && !pins.Any(row => row.SourceId == pin.SourceId && row.Id > pin.Id && row.Pinned && row.Changed)
                          join message in messages on pin.SourceId equals message.SourceId into targets
                          from message in targets.DefaultIfEmpty()
                          where selectedTopic == null || message != null
                          join document in documents on pin.SourceId equals document.SourceId into matches
                          from document in matches.DefaultIfEmpty()
                          select new
                          {
                              pin.Id, pin.SourceId, pin.Batch.ObservedAt,
                              Topic = message == null ? null : message.TopicId ??
                                  (forums.Any(forum => forum.Id == peer) ? CapturedForumTopic.GeneralId : (int?)null),
                              Active = (document == null || !document.Deleted) && !pins.Any(row => row.SourceId == pin.SourceId && row.Id > pin.Id && row.Changed),
                              Available = document != null, Deleted = document != null && document.Deleted,
                              Body = document == null ? null : document.Body,
                              Entities = document == null ? null : observations.Where(row => row.Id == document.ObservationId)
                                  .Select(row => row.TextEntities).FirstOrDefault(),
                              Kind = document == null ? null : media.Where(row => row.ObservationId == document.ObservationId)
                                  .OrderBy(row => row.Position).Select(row => row.DisplayKind ?? (row.Kind == CapturedMediaKind.Photo
                                      ? ArchivedMediaKind.Photo : row.Kind == CapturedMediaKind.Document
                                          ? ArchivedMediaKind.File : ArchivedMediaKind.Other)).Select(value => (ArchivedMediaKind?)value).FirstOrDefault(),
                          };
            int total = history.Count();
            int active = history.Count(row => row.Active);
            var query = current ? history.Where(row => row.Active) : history;
            if (before is { } position)
                query = query.Where(row => row.Id < position);
            var rows = query.OrderByDescending(row => row.Id).Take(size + 1).ToArray();
            var page = rows.Take(size).Select(row => new ReaderPin(row.Id, new(chat, row.SourceId.Value), row.ObservedAt, row.Active,
                row.Available, row.Deleted, TruncatePreview(ArchivedTextPreview.Conceal(row.Body, row.Entities)), row.Kind, row.Topic)).ToArray();
            return new ReaderPinPage(total, active, page, rows.Length > size ? rows[size - 1].Id : null);
        });
    }

    private sealed record PinUpdate(int Message, bool Pinned, int? Pts);

    private static PinUpdate? PinEvidence(CaptureInput input) => input switch
    {
        PinObservation pin => new(pin.MessageId, pin.Pinned, pin.Pts),
        MessageObservation { State: PresentMessage { Pinned: true } } message => new(message.MessageId, true, null),
        _ => null,
    };

    private static Dictionary<(PeerId Peer, SourceMessageId Source), ArchivedPin> LoadPinHeads(ArchiveDbContext db, AccountArchive scope,
        IEnumerable<CaptureInput> inputs, Dictionary<TelegramPeer, Peer> peers)
    {
        var selected = new HashSet<(PeerId Peer, SourceMessageId Source)>();
        foreach (var input in inputs)
            if (PinEvidence(input) is { } evidence && InputPeer(input) is { } peer && peers.TryGetValue(peer, out var chat))
                selected.Add((chat.Id, new(evidence.Message)));
        if (selected.Count == 0)
            return [];
        var chatIds = selected.Select(key => key.Peer).Distinct().ToArray();
        var messages = selected.Select(key => key.Source).Distinct().ToArray();
        var rows = db.InAccount<ArchivedPin>(scope).Where(row => chatIds.Contains(row.PeerId) && messages.Contains(row.SourceId));
        return rows.Where(row => !rows.Any(next => next.PeerId == row.PeerId && next.SourceId == row.SourceId && next.Id > row.Id))
            .AsEnumerable().Where(row => selected.Contains((row.PeerId, row.SourceId))).ToDictionary(row => (row.PeerId, row.SourceId));
    }

    private static bool RecordPin(ArchiveDbContext db, CaptureBatch batch, PeerId peer, PinUpdate evidence,
        Dictionary<(PeerId Peer, SourceMessageId Source), ArchivedPin> pins)
    {
        var key = (peer, new SourceMessageId(evidence.Message));
        if (pins.TryGetValue(key, out var previous) && (evidence.Pts is null || previous.Pts >= evidence.Pts))
            return false;
        bool changed = previous is null || previous.Pinned != evidence.Pinned;
        pins[key] = db.Add(new ArchivedPin
        {
            WorkspaceId = batch.WorkspaceId, AccountId = batch.AccountId, PeerId = peer, SourceId = key.Item2,
            BatchId = batch.Id, Id = db.AllocateId(), Pinned = evidence.Pinned, Pts = evidence.Pts, Changed = changed,
        }).Entity;
        return changed;
    }
}
