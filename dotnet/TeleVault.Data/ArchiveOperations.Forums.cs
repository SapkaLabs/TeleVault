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
        var counts = db.InAccount<CurrentConversation>(scope).Where(row => row.PeerId == peer && row.TopicId != null)
            .GroupBy(row => row.TopicId).Select(group => new { Topic = group.Key!.Value, Count = group.Count() })
            .ToDictionary(row => row.Topic, row => row.Count);
        if (!IsForum(db, scope, peer) && details.Count == 0 && counts.Count == 0)
            return new ReaderForum(false, []);

        var topics = counts.Keys.Concat(details.Keys).Append(1).Distinct().Select(id =>
        {
            details.TryGetValue(id, out var item);
            return new ReaderForumTopic(id, item?.Title ?? (id == 1 ? "General" : $"Topic {id}"), item?.IconColor,
                item?.Emoji is not 0 and { } emoji ? emoji.ToString(CultureInfo.InvariantCulture) : null,
                item?.Pinned == true, item?.Closed == true, counts.GetValueOrDefault(id));
        }).OrderByDescending(item => item.Id == 1).ThenByDescending(item => item.Pinned)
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
        return db.InAccount<ArchivedForumTopic>(scope).Any(row => row.PeerId == peer && row.Topic == topic) ||
            db.InAccount<CurrentConversation>(scope).Any(row => row.PeerId == peer && row.TopicId == topic) ||
            topic == 1 && IsForum(db, scope, peer) ? topic : null;
    }

    private static IQueryable<CurrentConversation> InTopic(IQueryable<CurrentConversation> messages, long chat, int? topic)
    {
        if (topic is null)
            return messages;
        var peer = new PeerId(chat);
        return messages.Where(row => row.PeerId == peer && row.TopicId == topic);
    }
}
