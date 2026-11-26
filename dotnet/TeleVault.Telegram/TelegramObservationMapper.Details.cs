using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class TelegramObservationMapper
{
    private static ArchivedMessageDetail? MessageDetail(MessageMedia? media, long? sent, List<Attachment> attachments) => media switch
    {
        null or MessageMediaPhoto or MessageMediaDocument => null,
        MessageMediaPoll value => ReadPoll(value.poll, value.results),
        MessageMediaGeoLive value => ReadLocation(value.geo, true, sent is { } start && value.period is > 0 and < int.MaxValue
            ? start + value.period : null),
        MessageMediaVenue value => ReadLocation(value.geo, false, null, Clip(value.title, 240), Clip(value.address, 500)),
        MessageMediaGeo value => ReadLocation(value.geo, false, null),
        MessageMediaContact value => new ArchivedMessageDetail.Contact(Clip(value.first_name, 120), Clip(value.last_name, 120),
            Clip(value.phone_number, 80), Clip(value.vcard, 4096)),
        MessageMediaWebPage { webpage: WebPage page } => new ArchivedMessageDetail.WebPreview(Clip(page.site_name, 160),
            Clip(page.title, 350), Clip(page.description, 1600), Clip(page.url, 2048),
            page.photo is not null && attachments.Count > 0 ? 0 : null),
        MessageMediaWebPage => new ArchivedMessageDetail.WebPreview(null, null, null, null, null),
        MessageMediaDice value => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Dice, Clip(value.emoticon, 24), Amount: value.value),
        MessageMediaInvoice value => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Invoice, Clip(value.title, 350),
            Clip(value.description, 1200), value.total_amount, Clip(value.currency, 12)),
        MessageMediaStory { story: StoryItem story } => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Story,
            Description: Clip(story.caption, 600), EndsAt: SourceTime(story.expire_date)),
        MessageMediaStory => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Story),
        MessageMediaGiveaway value => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Giveaway,
            Description: Clip(value.prize_description, 700), Amount: value.quantity, Unit: "prizes", EndsAt: SourceTime(value.until_date)),
        MessageMediaGiveawayResults value => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.GiveawayResults,
            Description: Clip(value.prize_description, 700), Amount: value.winners_count, Unit: "winners", EndsAt: SourceTime(value.until_date)),
        MessageMediaGame { game: { } game } => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Game, Clip(game.title, 350), Clip(game.description, 1200)),
        _ => new ArchivedMessageDetail.Special(ArchivedSpecialMedia.Unknown),
    };

    private static ArchivedMessageDetail.Location ReadLocation(GeoPoint? source, bool live, long? expiry,
        string? venue = null, string? address = null) => source is GeoPoint point &&
        point.lat is >= -90 and <= 90 && point.lon is >= -180 and <= 180
        ? new(live, point.lat, point.lon, point.flags.HasFlag(GeoPoint.Flags.has_accuracy_radius) && point.accuracy_radius >= 0
            ? point.accuracy_radius : null, expiry, venue, address)
        : new(live, null, null, null, expiry, venue, address);

    private static ArchivedMessageDetail.Poll ReadPoll(Poll? poll, PollResults? result) => new(
        Clip(poll?.question?.text, 4096), poll?.flags.HasFlag(Poll.Flags.quiz), poll?.flags.HasFlag(Poll.Flags.closed),
        (poll?.answers ?? []).Take(64).OfType<PollAnswer>().Where(answer => answer.option is { Length: > 0 and <= 128 })
            .Select(answer => new PollChoice(PollKey(answer.option), Clip(answer.text?.text, 1024) ?? "Answer unavailable"))
            .DistinctBy(answer => answer.Key).ToArray(),
        result is null ? null : new PollResultsSnapshot(
            result.flags.HasFlag(PollResults.Flags.has_total_voters) && result.total_voters >= 0 ? result.total_voters : null,
            (result.results ?? []).Take(64).Where(answer => answer?.option is { Length: > 0 and <= 128 })
                .Select(answer => new PollVotes(PollKey(answer.option),
                    answer.flags.HasFlag(PollAnswerVoters.Flags.has_voters) && answer.voters >= 0 ? answer.voters : null,
                    answer.flags.HasFlag(PollAnswerVoters.Flags.correct) ? true : null))
                .DistinctBy(answer => answer.Key).ToArray()));

    private static string PollKey(string option) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(option));

    private static PollObservation ReadPollUpdate(UpdateMessagePoll update) =>
        new(update.poll_id, ReadPeer(update.peer), update.msg_id > 0 ? update.msg_id : null,
            ReadPoll(update.poll, update.results));

    private MessageObservation ServiceObservation(MessageService message, TelegramPeer peer, SourceTransition? position,
        Func<Peer, string?> display)
    {
        var (kind, title, text) = message.action switch
        {
            MessageActionChatCreate create => (ArchivedServiceKind.Created, Clip(create.title, 350), "Chat created"),
            MessageActionChannelCreate create => (ArchivedServiceKind.Created, Clip(create.title, 350), "Channel created"),
            MessageActionChatEditTitle edit => (ArchivedServiceKind.TitleChanged, Clip(edit.title, 350), "Chat title changed"),
            MessageActionChatAddUser or MessageActionChatJoinedByLink or MessageActionChatJoinedByRequest =>
                (ArchivedServiceKind.Joined, null, "Member joined"),
            MessageActionChatDeleteUser => (ArchivedServiceKind.Left, null, "Member left"),
            MessageActionChatEditPhoto => (ArchivedServiceKind.PhotoChanged, null, "Chat photo changed"),
            MessageActionChatDeletePhoto => (ArchivedServiceKind.PhotoRemoved, null, "Chat photo removed"),
            MessageActionPinMessage => (ArchivedServiceKind.Pinned, null, "Message pinned"),
            MessageActionChatMigrateTo or MessageActionChannelMigrateFrom =>
                (ArchivedServiceKind.Migration, null, "Chat migration event"),
            _ => (ArchivedServiceKind.Other, null, "Telegram service event"),
        };
        var sent = SourceTime(message.date);
        TelegramPeer? sender = ReadPeer(message.from_id);
        int? topic = message.action is MessageActionTopicCreate ? message.id : TopicId(message.reply_to, peer);
        var topicDetails = (message.action, topic) switch
        {
            (MessageActionTopicCreate create, int id) => new CapturedForumTopic(id, Clip(create.title, 512),
                create.icon_color is >= 0 and <= 0xFFFFFF ? create.icon_color : null, create.icon_emoji_id != 0 ? create.icon_emoji_id : null),
            (MessageActionTopicEdit edit, int id) => new CapturedForumTopic(id, Clip(edit.title, 512),
                Emoji: edit.flags.HasFlag(MessageActionTopicEdit.Flags.has_icon_emoji_id) ? edit.icon_emoji_id : null,
                Closed: edit.flags.HasFlag(MessageActionTopicEdit.Flags.has_closed) ? edit.closed : null),
            _ => null,
        };
        string? related = message.action switch
        {
            MessageActionChatMigrateTo { channel_id: > 0 } moved => moved.channel_id.ToString(CultureInfo.InvariantCulture),
            MessageActionChannelMigrateFrom { chat_id: > 0 } moved => moved.chat_id.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
        ImmutableArray<CapturedMedia> media = [];
        if (message.action is MessageActionChatEditPhoto photo)
        {
            var attachments = new List<Attachment>(1);
            AddPhoto(photo.photo, attachments);
            media = [.. attachments.Select(attachment => attachment.Media)];
        }
        var state = new PresentMessage(text, media, sent, Sender: sender,
            SenderDisplay: message.from_id is { } actor ? display(actor) : null, Detail: new ArchivedMessageDetail.Service(kind, title, related),
            Topic: topic, TopicDetails: topicDetails, CustomEmoji: EmojiOriginals([], null, topicDetails?.Emoji));
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            sent, sender = sender?.Id, kind = sender?.Kind,
            action = message.action is { } action ? Convert.ToHexString(SHA256.HashData(Encode(action))) : null,
        });
        if (topic.HasValue)
            identity = [.. identity, .. JsonSerializer.SerializeToUtf8Bytes(topic)];
        return new MessageObservation(peer, message.id, position, ImmutableArray.Create(SHA256.HashData(identity)), state);
    }

    private static string? Clip(string? text, int limit) => string.IsNullOrWhiteSpace(text) ? null
        : text.Length <= limit ? text
        : text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
}
