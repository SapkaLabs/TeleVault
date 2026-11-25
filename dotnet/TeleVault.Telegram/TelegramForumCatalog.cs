using System.Collections.Immutable;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal static class TelegramForumCatalog
{
    internal const int PageSize = 100;
    private const int MaximumPages = 64;
    private const int MaximumTopics = LiveCaptureBatch.MaxInputs - 1; // Leave space for the peer profile.

    internal readonly record struct Cursor(DateTime Date, int MessageId, int TopicId);

    internal static async Task<ImmutableArray<CaptureInput>> ReadAsync(TelegramPeer peer,
        Func<Cursor, Task<Messages_ForumTopics>> readPage)
    {
        var topics = ImmutableArray.CreateBuilder<CaptureInput>();
        var observed = new HashSet<int>();
        var visited = new HashSet<Cursor>();
        Cursor cursor = default;
        for (int page = 0; page < MaximumPages && visited.Add(cursor); page++)
        {
            Messages_ForumTopics reply;
            try { reply = await readPage(cursor); }
            catch (TelegramCaptureUnavailableException error) when (!error.FloodWait) { break; }

            ForumTopic? last = null;
            foreach (var topic in ForPeer(peer, reply.topics))
            {
                last = topic;
                if (!observed.Add(topic.id))
                    continue;
                topics.Add(new ForumTopicObservation(peer, ReadTopic(topic)));
                if (topics.Count == MaximumTopics)
                    return topics.ToImmutable();
            }
            if (last is not { top_message: > 0 } || topics.Count >= reply.count)
                break;

            // Telegram can return a short page. Continue from the last topic's activity or creation date.
            var date = reply.flags.HasFlag(Messages_ForumTopics.Flags.order_by_create_date)
                ? last.date
                : reply.messages.FirstOrDefault(message => message.ID == last.top_message &&
                    TelegramObservationMapper.ReadPeer(message.Peer) == peer)?.Date ?? default;
            if (date <= DateTime.UnixEpoch)
                break;
            cursor = new(date, last.top_message, last.id);
        }
        return topics.ToImmutable();
    }

    internal static IEnumerable<ForumTopic> ForPeer(TelegramPeer peer, ForumTopicBase[] topics) =>
        topics.OfType<ForumTopic>().Where(topic => topic.id > 0 &&
            (topic.peer is null || TelegramObservationMapper.ReadPeer(topic.peer) == peer));

    internal static CapturedForumTopic ReadTopic(ForumTopic topic) => new(topic.id,
        topic.title is { Length: > 512 } title ? title[..(char.IsHighSurrogate(title[511]) ? 511 : 512)] : topic.title,
        topic.icon_color is >= 0 and <= 0xFFFFFF ? topic.icon_color : null,
        Math.Max(0, topic.icon_emoji_id), topic.flags.HasFlag(ForumTopic.Flags.closed),
        topic.flags.HasFlag(ForumTopic.Flags.short_) ? null : topic.flags.HasFlag(ForumTopic.Flags.pinned));
}
