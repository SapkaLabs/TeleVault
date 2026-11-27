using System.Globalization;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public long QueryRevision => _database.CommitRevision;

    public ReaderPeerInfo ReadPeerInformation(AccountArchive scope, long chat, long? message, int? topic,
        long? applicationUser = null, CancellationToken cancellation = default) => _database.ReadViewer(db =>
    {
        var summary = RequireChat(db, scope, chat);
        var chatPeer = new PeerId(chat);
        var permitted = PermittedPeers(db, scope, applicationUser);
        var (peer, name, kind, source) = ResolveProfileSubject(db, scope, chatPeer, message, permitted);
        var profile = peer is null ? null : db.InAccount<ArchivedPeerProfile>(scope).Where(row => row.PeerId == peer.Id)
            .OrderByDescending(row => row.Id).FirstOrDefault();
        var pictures = db.InAccount<ArchivedPeerPhoto>(scope).Where(row => peer != null && row.PeerId == peer.Id);
        var picture = peer is null ? null : pictures.OrderByDescending(row => row.Id)
            .Select(row => new { row.SourcePhoto, row.Thumbnail }).FirstOrDefault();
        int? selected = message is null ? ResolveTopic(db, scope, chat, topic) : null;
        var identity = new ReaderPeerIdentity(name, peer?.TelegramBroadcast == false ? ReaderPeerKind.Group : kind,
            source?.Value.ToString(CultureInfo.InvariantCulture), peer?.TelegramUsername, profile?.Bio,
            profile?.Participants ?? peer?.TelegramParticipants, picture?.SourcePhoto > 0 ? picture.Thumbnail : null,
            peer is not null && (picture?.SourcePhoto > 0 || pictures.Any(row => row.SourcePhoto > 0)));
        var route = message is null ? ReadRoute(db, scope, chat, permitted) : null;
        var oldest = route is null ? null : ConversationEdge(InTopic(Conversation(db, route), chat, selected), route, oldest: true)?.Anchor;
        var topicTitle = selected is { } topicId
            ? db.InAccount<ArchivedForumTopic>(scope).Where(row => row.PeerId == chatPeer && row.Topic == topicId)
                .OrderByDescending(row => row.Id).Select(row => row.Title).FirstOrDefault() ?? (topicId == 1 ? "General" : $"Topic {topicId}")
            : null;
        return new ReaderPeerInfo(summary.AccountName, identity, oldest, selected,
            Counts: route is null ? null : ReadArchiveCounts(db, scope, chat, selected, route.Other), TopicTitle: topicTitle,
            HistoryCounts: route is null ? null : HistoryCounts(ChangedConversation(db, route)));
    }, cancellation);

    public ReaderProfilePhotos ReadPeerPhotos(AccountArchive scope, long chat, long? message, long? before, long? snapshot,
        long? applicationUser = null)
    {
        const int size = 24;
        if (before is <= 0 || snapshot is <= 0 || snapshot is { } bound && (before is not { } cursor || cursor >= bound))
            throw new ArgumentException("Invalid profile photo position.");
        return _database.Read(db =>
        {
            RequireChat(db, scope, chat);
            var (peer, _, _, _) = ResolveProfileSubject(db, scope, new(chat), message, PermittedPeers(db, scope, applicationUser));
            if (peer is null)
                return snapshot is null ? new ReaderProfilePhotos(0, [], null) : throw MissingTarget();
            var rows = db.InAccount<ArchivedPeerPhoto>(scope).Where(row => row.PeerId == peer.Id);
            long head;
            if (snapshot is { } through)
            {
                if (!rows.Any(row => row.Id == through))
                    throw MissingTarget();
                head = through;
                rows = rows.Where(row => row.Id <= through);
            }
            else
                head = rows.OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault();
            if (head == 0)
                return new ReaderProfilePhotos(0, [], null);
            var current = rows.Where(row => row.SourcePhoto > 0 &&
                !rows.Any(newer => newer.SourcePhoto == row.SourcePhoto && newer.Id > row.Id));
            int total = current.Count();
            if (before is { } position)
                current = current.Where(row => row.Id < position);
            var page = current.OrderByDescending(row => row.Id).Take(size + 1)
                .Select(row => new ReaderProfilePhoto(row.Id, row.ObservedAt, row.Thumbnail, row.Id == head)).ToArray();
            return new ReaderProfilePhotos(total, page.Take(size).ToArray(), page.Length > size ? page[size - 1].Id : null,
                head);
        });
    }

    private static (Peer? Peer, string Name, ReaderPeerKind? Kind, SourcePeerId? Source) ResolveProfileSubject(
        ArchiveDbContext db, AccountArchive scope, PeerId chat, long? message, IQueryable<Peer>? permitted)
    {
        var peers = permitted ?? db.InAccount<Peer>(scope);
        if (message is null)
        {
            var peer = peers.SingleOrDefault(row => row.Id == chat) ?? throw MissingTarget();
            return (peer, peer.Name, (ReaderPeerKind)peer.Kind, peer.SourceId);
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(message.Value);
        var id = new SourceMessageId(message.Value);
        var sender = (from document in db.InAccount<SearchDocument>(scope)
                      join observation in db.InAccount<MessageObservationRow>(scope) on document.ObservationId equals observation.Id
                      where document.PeerId == chat && document.SourceId == id
                      select new { observation.SenderKind, observation.SenderId, observation.SenderDisplay }).SingleOrDefault()
            ?? throw MissingTarget();
        var known = sender.SenderKind is { } kind && sender.SenderId is { } source
            ? peers.SingleOrDefault(row => row.Kind == kind && row.SourceId == source) : null;
        return (known, sender.SenderDisplay ?? known?.Name ?? "Unknown sender", (ReaderPeerKind?)sender.SenderKind, sender.SenderId);
    }

    private static bool ValidPeerPhoto(DiscoveredPeerPhoto? value) => value is null ||
        value.Id >= 0 && (value.Thumbnail is null || value.Id > 0 && value.Thumbnail.Length is > 4 and <= 8192 &&
            OriginalPreviewTypes.FromPrefix(value.Thumbnail) == OriginalPreviewType.Jpeg);

    private static bool RecordPeerPhoto(ArchiveDbContext db, AccountArchive scope, PeerId peer, DiscoveredPeerPhoto observed, long now)
    {
        var history = db.InAccount<ArchivedPeerPhoto>(scope).Where(row => row.PeerId == peer);
        var latest = history.OrderByDescending(row => row.Id).Select(row => new { row.SourcePhoto, Available = row.Thumbnail != null }).FirstOrDefault();
        if ((latest is null && observed.Id == 0) ||
            (latest?.SourcePhoto == observed.Id && (latest.Available || observed.Thumbnail is null)))
            return false;
        var image = observed.Thumbnail;
        if (image is null && observed.Id > 0)
            image = history.Where(row => row.SourcePhoto == observed.Id && row.Thumbnail != null).OrderByDescending(row => row.Id)
                .Select(row => row.Thumbnail).FirstOrDefault();
        db.Add(new ArchivedPeerPhoto
        {
            WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), PeerId = peer,
            Id = db.AllocateId(), SourcePhoto = observed.Id, ObservedAt = now, Thumbnail = image,
        });
        return true;
    }

    private static bool RecordPeerProfile(ArchiveDbContext db, AccountArchive scope, PeerId peer, CapturedPeerProfile observed, long now)
    {
        var head = db.Set<ArchivedPeerProfile>().Local.Where(row => row.PeerId == peer && row.AccountId.Value == scope.AccountId &&
            row.WorkspaceId.Value == scope.WorkspaceId).OrderByDescending(row => row.Id).FirstOrDefault()
            ?? db.InAccount<ArchivedPeerProfile>(scope).Where(row => row.PeerId == peer).OrderByDescending(row => row.Id).FirstOrDefault();
        if (head is not null && head.Bio == observed.Bio && head.Participants == observed.Participants)
            return false;
        db.Add(new ArchivedPeerProfile
        {
            WorkspaceId = new(scope.WorkspaceId), AccountId = new(scope.AccountId), PeerId = peer,
            Id = db.AllocateId(), ObservedAt = now, Bio = observed.Bio, Participants = observed.Participants,
        });
        return true;
    }
}
