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
        bool known = details.Count != 0 || IsForum(db, scope, peer);
        var messages = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer);
        var captured = (known ? messages : messages.Where(row => row.TopicId != null))
            .GroupBy(row => row.TopicId).Select(group => new { Topic = group.Key, Count = group.Count() }).ToArray();
        if (!known && captured.Length == 0)
            return new ReaderForum(false, []);

        const int general = CapturedForumTopic.GeneralId;
        var counts = captured.GroupBy(row => row.Topic ?? general).ToDictionary(group => group.Key, group => group.Sum(row => row.Count));
        if (!known)
            counts[general] = counts.GetValueOrDefault(general) + messages.Count(row => row.TopicId == null);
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

    private static bool IsForum(ArchiveDbContext db, AccountArchive scope, PeerId chat) =>
        db.InAccount<Peer>(scope).Any(row => row.Id == chat && row.TelegramForum == true);

    private static int? ResolveTopic(ArchiveDbContext db, AccountArchive scope, long chat, int? requested)
    {
        if (requested is <= 0)
            throw new ArgumentException("Invalid archived topic.");
        if (requested is not { } topic)
            return null;
        var peer = new PeerId(chat);
        var catalog = db.InAccount<ArchivedForumTopic>(scope).Where(row => row.PeerId == peer);
        var messages = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer);
        bool captured = topic == CapturedForumTopic.GeneralId
            ? IsForum(db, scope, peer) || catalog.Any() || messages.Any(row => row.TopicId != null)
            : catalog.Any(row => row.Topic == topic) || messages.Any(row => row.TopicId == topic);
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
