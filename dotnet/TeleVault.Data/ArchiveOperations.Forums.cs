using System.Globalization;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public ReaderForum ReadForum(AccountArchive scope, long chat) => _database.Read(db =>
    {
        RequireChat(db, scope, chat);
        var peer = new PeerId(chat);
        var rows = db.InAccount<ArchivedForumTopic>(scope).Where(row => row.PeerId == peer);
        var details = rows.Where(row => !rows.Any(newer => newer.Topic == row.Topic && newer.Id > row.Id))
            .ToDictionary(row => row.Topic);
        if (details.Count == 0 && !ReaderForums(db, scope).Any(row => row.Id == peer))
            return new ReaderForum(false, []);

        var captured = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer)
            .GroupBy(row => row.TopicId).Select(group => new { Topic = group.Key, Count = group.Count() }).ToArray();

        const int general = CapturedForumTopic.GeneralId;
        var counts = captured.GroupBy(row => row.Topic ?? general).ToDictionary(group => group.Key, group => group.Sum(row => row.Count));
        var topics = counts.Keys.Concat(details.Keys).Append(general).Distinct().Select(id =>
        {
            details.TryGetValue(id, out var item);
            return new ReaderForumTopic(id, item?.Title ?? (id == general ? "General" : $"Topic {id}"), item?.IconColor,
                item?.Emoji is not 0 and { } emoji ? emoji.ToString(CultureInfo.InvariantCulture) : null,
                item?.Pinned == true, item?.Closed == true, counts.GetValueOrDefault(id));
        }).OrderByDescending(item => item.Id == general).ThenByDescending(item => item.Pinned)
            .ThenBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Id).ToArray();
        return new ReaderForum(true, topics, ReadCustomEmoji(db, scope, topics.Select(topic => topic.IconEmoji)));
    });

    private static IQueryable<Peer> ReaderForums(ArchiveDbContext db, AccountArchive scope)
    {
        var catalog = db.InAccount<ArchivedForumTopic>(scope);
        var messages = db.InAccount<CurrentConversation>(scope);
        return db.InAccount<Peer>(scope).Where(peer => peer.TelegramForum == true || catalog.Any(row => row.PeerId == peer.Id) ||
            messages.Any(row => row.PeerId == peer.Id && row.TopicId != null));
    }

    private static Dictionary<ReaderAnchor, int?> ReadSourceTopics(ArchiveDbContext db, AccountArchive scope, IEnumerable<ReaderAnchor> anchors)
    {
        var requested = anchors.ToHashSet();
        if (requested.Count == 0)
            return [];
        var peers = requested.Select(anchor => new PeerId(anchor.Chat)).Distinct().ToArray();
        var messages = requested.Select(anchor => new SourceMessageId(anchor.Message)).Distinct().ToArray();
        var forums = ReaderForums(db, scope);
        return db.InAccount<CurrentConversation>(scope).Where(row => peers.Contains(row.PeerId) && messages.Contains(row.SourceId))
            .Select(row => new
            {
                row.PeerId, row.SourceId,
                Topic = row.TopicId ?? (forums.Any(forum => forum.Id == row.PeerId) ? CapturedForumTopic.GeneralId : (int?)null),
            }).AsEnumerable()
            .Select(row => (Anchor: new ReaderAnchor(row.PeerId.Value, row.SourceId.Value), row.Topic))
            .Where(row => requested.Contains(row.Anchor))
            .ToDictionary(row => row.Anchor, row => row.Topic);
    }

    private static int? ResolveTopic(ArchiveDbContext db, AccountArchive scope, long chat, int? requested)
    {
        if (requested is <= 0)
            throw new ArgumentException("Invalid archived topic.");
        if (requested is not { } topic)
            return null;
        var peer = new PeerId(chat);
        if (topic == CapturedForumTopic.GeneralId)
            return ReaderForums(db, scope).Any(row => row.Id == peer) ? topic : null;
        var catalog = db.InAccount<ArchivedForumTopic>(scope).Where(row => row.PeerId == peer);
        var messages = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer);
        bool captured = catalog.Any(row => row.Topic == topic) || messages.Any(row => row.TopicId == topic);
        return captured ? topic : null;
    }

    private static IQueryable<CurrentConversation> InTopic(IQueryable<CurrentConversation> messages, long chat, int? topic)
    {
        if (topic is null)
            return messages;
        var peer = new PeerId(chat);
        // A confirmed forum can have General messages captured before the forum was discovered.
        return topic == CapturedForumTopic.GeneralId
            ? messages.Where(row => row.PeerId == peer && (row.TopicId == topic || row.TopicId == null))
            : messages.Where(row => row.PeerId == peer && row.TopicId == topic);
    }
}
