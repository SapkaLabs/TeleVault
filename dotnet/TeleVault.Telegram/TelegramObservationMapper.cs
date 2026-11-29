using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal enum TelegramCaptureSecret { Evidence = 1, OriginalReference = 2, PeerCache = 3 }

/// <summary>Turns public Telegram replies into archive observations without changing the receive position.</summary>
internal sealed partial class TelegramObservationMapper(Func<TelegramCaptureSecret, byte[], ImmutableArray<byte>> protect)
{
    internal IEnumerable<CaptureInput> MapUpdate(Update update, Func<Peer, string?> display, Func<long, User?>? users = null) => update switch
    {
        UpdateNewChannelMessage item => [PositionedMessage(item.message, item.pts, item.pts_count, channel: true, display, users)],
        UpdateEditChannelMessage item => [PositionedMessage(item.message, item.pts, item.pts_count, channel: true, display, users)],
        UpdateNewMessage item => [PositionedMessage(item.message, item.pts, item.pts_count, channel: false, display, users)],
        UpdateEditMessage item => [PositionedMessage(item.message, item.pts, item.pts_count, channel: false, display, users)],
        UpdateDeleteChannelMessages { channel_id: > 0, messages.Length: > 0 } deleted
            when deleted.messages.All(id => id > 0) => ChannelDeletions(deleted),
        UpdateDeleteMessages or UpdateDeleteChannelMessages => [Unresolved(update)],
        UpdateMessagePoll { poll_id: not 0 } poll when poll.peer is null || ReadPeer(poll.peer) is not null => [ReadPollUpdate(poll)],
        UpdateMessageReactions { msg_id: > 0, saved_peer_id: null } change
            when ReadPeer(change.peer) is { } peer && ReadReactions(change.reactions) is { } reactions =>
            [new ReactionObservation(peer, change.msg_id, reactions, EmojiOriginals([], reactions))],
        UpdatePinnedMessages { pts: > 0, messages.Length: > 0 } pins when ReadPeer(pins.peer) is { } peer =>
            Pins(peer, pins.messages, pins.pts, pins.flags.HasFlag(UpdatePinnedMessages.Flags.pinned)),
        UpdatePinnedChannelMessages { channel_id: > 0, pts: > 0, messages.Length: > 0 } pins =>
            Pins(new(TelegramPeerKind.Channel, pins.channel_id), pins.messages, pins.pts, pins.flags.HasFlag(UpdatePinnedChannelMessages.Flags.pinned)),
        UpdatePinnedForumTopics { order: not null } pins when ReadPeer(pins.peer) is { } peer =>
            [new ForumPinOrder(peer, [.. pins.order.Where(id => id > 0).Distinct()])],
        UpdateChatParticipantAdd { chat_id: > 0, user_id: > 0 } join =>
            [new GroupMembershipObservation(new(TelegramPeerKind.Group, join.chat_id), join.user_id,
                GroupMembership.Current, SourceTime(join.date))],
        UpdateChatParticipantDelete { chat_id: > 0, user_id: > 0 } leave =>
            [new GroupMembershipObservation(new(TelegramPeerKind.Group, leave.chat_id), leave.user_id,
                GroupMembership.Former, null)],
        UpdateChatParticipant { chat_id: > 0, user_id: > 0 } membership =>
            MapMembership(new(TelegramPeerKind.Group, membership.chat_id), membership.user_id, membership.date,
                membership.prev_participant is not null, membership.new_participant is not null),
        UpdateChannelParticipant { channel_id: > 0, user_id: > 0 } membership =>
            MapMembership(new(TelegramPeerKind.Channel, membership.channel_id), membership.user_id, membership.date,
                IsChannelMember(membership.prev_participant), IsChannelMember(membership.new_participant)),
        UpdateFolderPeers { pts: > 0, folder_peers.Length: > 0 } archive => ArchiveMemberships(archive),
        _ => [new OutsideMessageArchive()],
    };

    private static IEnumerable<CaptureInput> Pins(TelegramPeer peer, int[] ids, int pts, bool pinned) =>
        ids.Where(id => id > 0).Distinct().Select(id => new PinObservation(peer, id, pinned, pts));

    private static IEnumerable<CaptureInput> ArchiveMemberships(UpdateFolderPeers update)
    {
        foreach (var item in update.folder_peers)
        {
            if (item is { folder_id: 0 or 1 } && ReadPeer(item.peer) is { } peer)
                yield return new TelegramArchiveMembership(peer, item.folder_id == 1);
            else
                yield return new OutsideMessageArchive();
        }
    }

    private CaptureInput PositionedMessage(MessageBase message, int pts, int count, bool channel, Func<Peer, string?> display,
        Func<long, User?>? users)
    {
        TelegramPeer? peer = ReadPeer(message.Peer);
        SourceTransition? position = null;
        if (pts > 0 && count > 0 && peer is not null && (peer.Kind == TelegramPeerKind.Channel) == channel)
            position = new SourceTransition(channel ? peer.Id : 0, pts);
        return MapMessage(message, position, display, users: users);
    }

    internal CaptureInput MapMessage(MessageBase input, SourceTransition? position, Func<Peer, string?> display,
        TelegramPeer? requested = null, Func<long, User?>? users = null)
    {
        TelegramPeer? peer = ReadPeer(input.Peer);
        if (input.ID <= 0 || peer is null || requested is not null && peer != requested)
            return Unresolved(input, requested ?? peer, input.ID > 0 ? input.ID : null);
        if (input is MessageService service)
            return ServiceObservation(service, peer, position, display) with
            {
                SenderProfile = GroupSenderProfile(peer, ReadPeer(service.from_id), users),
                Membership = ServiceMembership(service, peer),
            };
        if (input is not Message message)
            return Unresolved(input, peer, input.ID);

        TelegramPeer? sender = ReadPeer(message.From);
        long? sent = SourceTime(message.date);
        long? edited = SourceTime(message.edit_date);
        var reply = message.reply_to as MessageReplyHeader;
        var replyPeer = ReadPeer(reply?.reply_to_peer_id);
        int? replyTo = reply is { reply_to_msg_id: > 0 } && (reply.reply_to_peer_id is null || replyPeer is not null)
            ? reply.reply_to_msg_id : null;
        var replyQuote = replyTo.HasValue && Clip(reply?.quote_text, CapturedReplyQuote.MaxLength) is { } quote
            ? new CapturedReplyQuote(quote, TextEntities(reply?.quote_entities, quote.Length)) : null;
        bool outgoing = message.flags.HasFlag(Message.Flags.out_);
        var media = new List<Attachment>();
        MapMedia(message.media, media, depth: 0);
        string body = message.message ?? string.Empty;
        var detail = MessageDetail(message.media, sent, media);
        if (detail is ArchivedMessageDetail.Location location && MapPoint(message.media) is { } point &&
            location.Latitude.HasValue && location.Longitude.HasValue)
            detail = location with { MapPosition = AddMapPreview(point, media), MapPositionAt = edited ?? sent };
        var entities = TextEntities(message.entities, body.Length);
        var reactions = ReadReactions(message.reactions);
        var state = new PresentMessage(body, [.. media.Select(item => item.Media)], sent, edited,
            outgoing, replyTo, sender, message.From is { } from ? display(from) : null, entities,
            ReadForward(message.fwd_from), message.grouped_id == 0 ? null : message.grouped_id,
            detail, message.media is MessageMediaPoll { poll.id: not 0 } poll ? poll.poll.id : null,
            reactions, message.flags.HasFlag(Message.Flags.pinned), TopicId(message.reply_to, peer),
            CustomEmoji: EmojiOriginals(entities, reactions),
            ReplyPeer: replyTo.HasValue && replyPeer != peer ? replyPeer : null, ReplyQuote: replyQuote);

        byte[] identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            state.Body, state.SentAt, state.EditedAt, state.Outgoing, state.ReplyTo,
            SenderKind = sender?.Kind, SenderId = sender?.Id,
            Entities = message.entities?.Select(entity => Convert.ToHexString(SHA256.HashData(Encode(entity)))).ToArray(),
            Media = media.Select(item => new
            {
                item.Media.Kind, item.Media.SourceId, item.Media.Mime, item.Media.FileName, item.Media.Length, item.Digest,
            }).ToArray(),
        });
        // Web-page text was not part of the original fingerprint. Include it to distinguish changes to a captured preview.
        if (detail is ArchivedMessageDetail.WebPreview or ArchivedMessageDetail.Location)
            identity = [.. identity, .. JsonSerializer.SerializeToUtf8Bytes(detail)];
        if (state.Topic is { } topic)
            identity = [.. identity, .. JsonSerializer.SerializeToUtf8Bytes(topic)];
        if (state.ReplyPeer is not null || state.ReplyQuote is not null)
            identity = [.. identity, .. JsonSerializer.SerializeToUtf8Bytes(new
            {
                PeerKind = state.ReplyPeer?.Kind, PeerId = state.ReplyPeer?.Id, state.ReplyQuote,
            })];
        return new MessageObservation(peer, message.id, position, ImmutableArray.Create(SHA256.HashData(identity)), state,
            GroupSenderProfile(peer, sender, users));
    }

    internal static bool IsChannelMember(ChannelParticipantBase? participant) =>
        participant is ChannelParticipant or ChannelParticipantSelf or ChannelParticipantCreator or ChannelParticipantAdmin ||
        participant is ChannelParticipantBanned restricted && !restricted.flags.HasFlag(ChannelParticipantBanned.Flags.left);

    private static IEnumerable<CaptureInput> MapMembership(TelegramPeer peer, long user, DateTime date, bool wasMember, bool isMember) =>
        isMember == wasMember ? [new OutsideMessageArchive()] :
        [new GroupMembershipObservation(peer, user, isMember ? GroupMembership.Current : GroupMembership.Former, SourceTime(date))];

    private static ImmutableArray<GroupMembershipObservation> ServiceMembership(MessageService message, TelegramPeer group)
    {
        if (group.Kind is not (TelegramPeerKind.Group or TelegramPeerKind.Channel))
            return [];
        long? date = SourceTime(message.date);
        if (message.action is MessageActionChatDeleteUser { user_id: > 0 } removed)
            return [new(group, removed.user_id, GroupMembership.Former, date)];
        IEnumerable<long> users = message.action switch
        {
            MessageActionChatCreate created => created.users ?? [],
            MessageActionChatAddUser added => added.users ?? [],
            MessageActionChatJoinedByLink or MessageActionChatJoinedByRequest when message.from_id is PeerUser sender => [sender.user_id],
            _ => [],
        };
        return [.. users.Where(user => user > 0).Distinct().Take(GroupRosterObservation.MemberLimit)
            .Select(user => new GroupMembershipObservation(group, user, GroupMembership.Current, date))];
    }

    private static CapturedGroupProfile? GroupSenderProfile(TelegramPeer peer, TelegramPeer? sender, Func<long, User?>? users) =>
        peer.Kind is TelegramPeerKind.Group or TelegramPeerKind.Channel && sender is { Kind: TelegramPeerKind.User } &&
        users?.Invoke(sender.Id) is { } user && user.id == sender.Id ? GroupProfile(user) : null;

    internal static CapturedGroupProfile GroupProfile(User user)
    {
        bool fullPhoto = !user.flags.HasFlag(User.Flags.min) || user.flags.HasFlag(User.Flags.apply_min_photo);
        DiscoveredPeerPhoto? photo = !fullPhoto ? null : user.photo switch
        {
            UserProfilePhoto { photo_id: > 0 } picture => new(picture.photo_id,
                TelegramAttachmentThumbnail.Inflate(picture.stripped_thumb)?.Jpeg.ToArray()),
            _ => null,
        };
        return new(Clip($"{user.first_name} {user.last_name}", CapturedGroupProfile.NameLimit)?.Trim(),
            Clip(user.username, CapturedGroupProfile.UsernameLimit), Photo: photo);
    }

    private static int? TopicId(MessageReplyHeaderBase? header, TelegramPeer peer)
    {
        if (header is not MessageReplyHeader reply || !reply.flags.HasFlag(MessageReplyHeader.Flags.forum_topic))
            return null;
        if (reply.reply_to_top_id > 0)
            return reply.reply_to_top_id;
        return reply.reply_to_msg_id > 0 && (reply.reply_to_peer_id is null || ReadPeer(reply.reply_to_peer_id) == peer)
            ? reply.reply_to_msg_id : null;
    }

    private ImmutableArray<CapturedEmojiOriginal> EmojiOriginals(ImmutableArray<ArchivedTextEntity> entities,
        ArchiveReactionSet? reactions, long? topicIcon = null) =>
        [.. entities.Where(item => item.Kind == ArchivedTextKind.CustomEmoji).Select(item => item.Value)
            .Concat(reactions?.Counts.Where(item => item.Kind == ArchivedReactionKind.CustomEmoji).Select(item => item.Value) ?? [])
            .Select(CapturedEmojiOriginal.ReadId).OfType<long>().Concat(topicIcon is not 0 and { } id ? [id] : [])
            .Distinct().Take(CapturedEmojiOriginal.PerObservation)
            .Select(id => new CapturedEmojiOriginal(id, protect(TelegramCaptureSecret.OriginalReference,
                Encode(new InputDocument { id = id, file_reference = [] }, TelegramOriginalLocation.DeferredEmojiCenter))))];

    private static CapturedForward? ReadForward(MessageFwdHeader? header)
    {
        if (header is null)
            return null;
        if (header.saved_from_msg_id > 0 && ReadPeer(header.saved_from_peer) is { } saved)
            return new CapturedForward(saved, header.saved_from_msg_id);
        var source = ReadPeer(header.from_id);
        return new CapturedForward(source, source?.Kind == TelegramPeerKind.Channel && header.channel_post > 0
            ? header.channel_post : null);
    }

    private static ImmutableArray<ArchivedTextEntity> TextEntities(MessageEntity[]? entities, int textLength)
    {
        if (entities is null)
            return [];
        var result = ImmutableArray.CreateBuilder<ArchivedTextEntity>();
        foreach (var entity in entities.Take(256))
        {
            if (entity.Offset < 0 || entity.Length <= 0 || entity.Offset > textLength - entity.Length)
                continue;
            ArchivedTextKind? kind = entity switch
            {
                MessageEntityBold => ArchivedTextKind.Bold,
                MessageEntityItalic => ArchivedTextKind.Italic,
                MessageEntityUnderline => ArchivedTextKind.Underline,
                MessageEntityStrike => ArchivedTextKind.Strike,
                MessageEntityCode => ArchivedTextKind.Code,
                MessageEntityPre => ArchivedTextKind.Pre,
                MessageEntityBlockquote => ArchivedTextKind.Quote,
                MessageEntityMention or MessageEntityMentionName => ArchivedTextKind.Mention,
                MessageEntityEmail => ArchivedTextKind.Email,
                MessageEntityUrl => ArchivedTextKind.Url,
                MessageEntityTextUrl => ArchivedTextKind.TextUrl,
                MessageEntitySpoiler => ArchivedTextKind.Spoiler,
                MessageEntityHashtag => ArchivedTextKind.Hashtag,
                MessageEntityCashtag => ArchivedTextKind.Cashtag,
                MessageEntityCustomEmoji { document_id: not 0 } => ArchivedTextKind.CustomEmoji,
                _ => null,
            };
            if (kind is null)
                continue;
            string? value = entity switch
            {
                MessageEntityTextUrl { url.Length: <= 2048 } link => link.url,
                MessageEntityPre { language.Length: <= 64 } pre => pre.language,
                MessageEntityCustomEmoji custom => custom.document_id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
            result.Add(new(kind.Value, entity.Offset, entity.Length, value));
        }
        return result.ToImmutable();
    }

    private static IEnumerable<CaptureInput> ChannelDeletions(UpdateDeleteChannelMessages deleted)
    {
        var peer = new TelegramPeer(TelegramPeerKind.Channel, deleted.channel_id);
        var transition = deleted.pts > 0 && deleted.pts_count > 0 ? new SourceTransition(peer.Id, deleted.pts) : null;
        foreach (int id in deleted.messages)
            yield return new MessageObservation(peer, id, transition, [1], new DeletedMessage());
    }

    private UnresolvedCapture Unresolved(IObject input, TelegramPeer? peer = null, int? message = null) =>
        new(peer, message, protect(TelegramCaptureSecret.Evidence, Encode(input)));

    private void MapMedia(MessageMedia? input, List<Attachment> media, int depth)
    {
        switch (input)
        {
            case null:
                break;
            case MessageMediaPhoto photo:
                AddPhoto(photo.photo, media);
                if (photo.video is not null)
                    AddDocument(photo.video, media);
                break;
            case MessageMediaDocument document:
                AddDocument(document.document, media);
                foreach (var alternate in document.alt_documents ?? [])
                    AddDocument(alternate, media);
                if (document.video_cover is not null)
                    AddPhoto(document.video_cover, media);
                break;
            case MessageMediaWebPage { webpage: WebPage page }:
                if (page.photo is not null)
                    AddPhoto(page.photo, media);
                if (page.document is not null)
                    AddDocument(page.document, media);
                break;
            case MessageMediaGame { game: { } game }:
                AddPhoto(game.photo, media);
                if (game.document is not null)
                    AddDocument(game.document, media);
                break;
            case MessageMediaPaidMedia paid when depth < 12:
                foreach (var item in paid.extended_media ?? [])
                {
                    if (item is MessageExtendedMedia unlocked)
                        MapMedia(unlocked.media, media, depth + 1);
                    else
                        AddEvidence(item, media);
                }
                break;
            case MessageMediaStory { story: StoryItem story } when depth < 12:
                MapMedia(story.media, media, depth + 1);
                break;
            case MessageMediaInvoice invoice when depth < 12:
                if (invoice.photo is WebDocument invoicePhoto)
                    AddTelegramWebDocument(invoicePhoto, media);
                if (invoice.extended_media is MessageExtendedMedia invoiceMedia)
                    MapMedia(invoiceMedia.media, media, depth + 1);
                else if (invoice.extended_media is { } preview)
                    AddEvidence(preview, media);
                AddEvidence(invoice, media);
                break;
            default:
                AddEvidence(input, media);
                break;
        }
    }

    private void AddPhoto(PhotoBase? input, List<Attachment> media)
    {
        if (input is Photo { id: > 0, LargestPhotoSize: { } size } photo)
        {
            var location = new InputPhotoFileLocation
            {
                id = photo.id, access_hash = photo.access_hash, file_reference = photo.file_reference ?? [], thumb_size = size.Type,
            };
            var (width, height) = size switch
            {
                PhotoSize dimensions => (dimensions.w, dimensions.h),
                PhotoSizeProgressive dimensions => (dimensions.w, dimensions.h),
                PhotoCachedSize dimensions => (dimensions.w, dimensions.h),
                _ => (0, 0),
            };
            AddOriginal(media, CapturedMediaKind.Photo, photo.id, photo.dc_id, location, "image/jpeg", null, size.FileSize,
                ArchivedMediaKind.Photo, width, height, thumbnail: TelegramAttachmentThumbnail.Select(photo.sizes, size.Type));
        }
        else
            media.Add(new Attachment(new CapturedMedia(CapturedMediaKind.Photo, null, null, null, null)));
    }

    private void AddDocument(DocumentBase? input, List<Attachment> media)
    {
        if (input is Document { id: > 0 } document)
        {
            var location = new InputDocumentFileLocation
            {
                id = document.id, access_hash = document.access_hash, file_reference = document.file_reference ?? [], thumb_size = string.Empty,
            };
            var video = document.attributes?.OfType<DocumentAttributeVideo>().FirstOrDefault();
            var image = document.attributes?.OfType<DocumentAttributeImageSize>().FirstOrDefault();
            var audio = document.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
            var kind = document.attributes?.Any(item => item is DocumentAttributeSticker) == true ? ArchivedMediaKind.Sticker
                : video?.flags.HasFlag(DocumentAttributeVideo.Flags.round_message) == true ? ArchivedMediaKind.RoundVideo
                : document.attributes?.Any(item => item is DocumentAttributeAnimated) == true || document.mime_type == "image/gif"
                    ? ArchivedMediaKind.Animation
                : video is not null ? ArchivedMediaKind.Video
                : audio is not null ? audio.flags.HasFlag(DocumentAttributeAudio.Flags.voice) ? ArchivedMediaKind.Voice : ArchivedMediaKind.Audio
                : ArchivedMediaKind.File;
            AddOriginal(media, CapturedMediaKind.Document, document.id, document.dc_id, location,
                document.mime_type, document.Filename, document.size, kind, video?.w ?? image?.w ?? 0,
                video?.h ?? image?.h ?? 0, video?.duration ?? audio?.duration, TelegramAttachmentThumbnail.Select(document.thumbs));
        }
        else
            media.Add(new Attachment(new CapturedMedia(CapturedMediaKind.Document, null, null, null, null)));
    }

    private void AddTelegramWebDocument(WebDocument document, List<Attachment> media)
    {
        if (document.size < 0 || string.IsNullOrEmpty(document.url))
            return;
        string? name = document.attributes?.OfType<DocumentAttributeFilename>().FirstOrDefault()?.file_name;
        byte[] digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { document.url, document.size, document.mime_type, name }));
        long source = BinaryPrimitives.ReadInt64LittleEndian(digest) & long.MaxValue;
        var location = new InputWebFileLocation { url = document.url, access_hash = document.access_hash };
        var reference = protect(TelegramCaptureSecret.OriginalReference, Encode(location, 0));
        media.Add(new Attachment(new CapturedMedia(CapturedMediaKind.Other, Math.Max(source, 1), document.mime_type,
            name, document.size, reference), Convert.ToHexString(digest)));
    }

    private static GeoPoint? MapPoint(MessageMedia? media) => (media switch
    {
        MessageMediaGeo location => location.geo,
        MessageMediaVenue venue => venue.geo,
        _ => null,
    }) as GeoPoint;

    private int AddMapPreview(GeoPoint point, List<Attachment> media)
    {
        var coordinate = new InputGeoPoint { lat = point.lat, lon = point.lon };
        if (point.flags.HasFlag(GeoPoint.Flags.has_accuracy_radius) && point.accuracy_radius >= 0)
        {
            coordinate.flags = InputGeoPoint.Flags.has_accuracy_radius;
            coordinate.accuracy_radius = point.accuracy_radius;
        }
        var location = new InputWebFileGeoPointLocation
        {
            geo_point = coordinate, access_hash = point.access_hash, w = 480, h = 270, zoom = 15, scale = 1,
        };
        byte[] digest = SHA256.HashData(Encode(coordinate));
        long source = Math.Max(1, BinaryPrimitives.ReadInt64LittleEndian(digest) & long.MaxValue);
        var reference = protect(TelegramCaptureSecret.OriginalReference, Encode(location, 0));
        int position = media.Count;
        media.Add(new(new(CapturedMediaKind.Photo, source, "image/jpeg", "Telegram map preview", null,
            reference, DisplayKind: ArchivedMediaKind.Photo), Convert.ToHexString(digest)));
        return position;
    }

    private void AddOriginal(List<Attachment> items, CapturedMediaKind kind, long id, int dc, InputFileLocationBase location,
        string? mime, string? name, long length, ArchivedMediaKind display, int width, int height, double? duration = null,
        RetainedAttachmentThumbnail? thumbnail = null)
    {
        var locator = dc > 0 && length >= 0
            ? protect(TelegramCaptureSecret.OriginalReference, Encode(location, dc)) : ImmutableArray<byte>.Empty;
        items.Add(new Attachment(new CapturedMedia(kind, id, mime, name, length >= 0 ? length : null, locator,
            DisplayKind: display, Width: width is > 0 and <= 32768 ? width : null, Height: height is > 0 and <= 32768 ? height : null,
            DurationSeconds: duration is > 0 and < double.PositiveInfinity ? duration : null, Thumbnail: thumbnail,
            SourceVariant: location is InputPhotoFileLocation { thumb_size.Length: > 0 and <= 8 } photo ? photo.thumb_size : null)));
    }

    private void AddEvidence(IObject value, List<Attachment> items)
    {
        byte[] raw = Encode(value);
        string digest = Convert.ToHexString(SHA256.HashData(raw));
        items.Add(new Attachment(new CapturedMedia(CapturedMediaKind.Other, null, null, null, null,
            ProtectedMetadata: protect(TelegramCaptureSecret.Evidence, raw)), digest));
    }

    internal static byte[] Encode(IObject value, int? dataCenter = null)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        if (dataCenter is { } dc)
            writer.Write(dc);
        value.WriteTL(writer);
        writer.Flush();
        return buffer.ToArray();
    }

    private static long? SourceTime(DateTime date) => date <= DateTime.UnixEpoch ? null :
        new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)).ToUnixTimeSeconds();

    internal static TelegramPeer? ReadPeer(Peer? peer) => peer switch
    {
        PeerUser { user_id: > 0 } user => new TelegramPeer(TelegramPeerKind.User, user.user_id),
        PeerChat { chat_id: > 0 } chat => new TelegramPeer(TelegramPeerKind.Group, chat.chat_id),
        PeerChannel { channel_id: > 0 } channel => new TelegramPeer(TelegramPeerKind.Channel, channel.channel_id),
        _ => null,
    };

    private sealed record Attachment(CapturedMedia Media, string? Digest = null);
}
