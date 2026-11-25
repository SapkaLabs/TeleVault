using System.Collections.Immutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class TelegramDifferenceTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch.AddDays(1);
    private static readonly TelegramPeer Channel = new(TelegramPeerKind.Channel, 120);
    private static readonly TelegramObservationMapper Mapper = new((purpose, _) => [(byte)purpose]);

    [TestMethod]
    public void ForumTopicMappingUsesForumTopMessageInsteadOfAnOrdinaryReply()
    {
        var peer = new PeerChannel { channel_id = Channel.Id };
        var message = MakeMessage("Synthetic forum proof", 19, peer);
        message.reply_to = new MessageReplyHeader
        {
            flags = MessageReplyHeader.Flags.forum_topic | MessageReplyHeader.Flags.has_reply_to_top_id,
            reply_to_msg_id = 18, reply_to_top_id = 11,
        };
        var content = (PresentMessage)((MessageObservation)Mapper.MapMessage(message, null, _ => null)).State;
        Assert.AreEqual(11, content.Topic);
        Assert.AreEqual(18, content.ReplyTo);
        ((MessageReplyHeader)message.reply_to).flags = MessageReplyHeader.Flags.has_reply_to_top_id;
        Assert.IsNull(((PresentMessage)((MessageObservation)Mapper.MapMessage(message, null, _ => null)).State).Topic);

        var created = new MessageService { peer_id = peer, id = 11, action = new MessageActionTopicCreate
        {
            title = "Synthetic proof station", icon_color = 0xABCDEF, icon_emoji_id = 100,
        } };
        var state = (PresentMessage)((MessageObservation)Mapper.MapMessage(created, null, _ => null)).State;
        Assert.AreEqual(new CapturedForumTopic(11, "Synthetic proof station", 0xABCDEF, 100), state.TopicDetails);
    }

    [TestMethod]
    public async Task ForumCatalogFollowsShortPagesAndStopsWhenTelegramRepeatsACursor()
    {
        var peer = new PeerChannel { channel_id = Channel.Id };
        var other = new PeerChannel { channel_id = Channel.Id + 1 };
        var general = new ForumTopic { id = 1, top_message = 120, date = Start, title = "General", peer = peer };
        var proofs = new ForumTopic
        {
            id = 71, top_message = 119, date = Start.AddHours(2), title = "Proofs", peer = peer,
            flags = ForumTopic.Flags.closed | ForumTopic.Flags.pinned,
        };
        var activity = Start.AddHours(5);
        var pages = new[]
        {
            new Messages_ForumTopics { count = 5, topics = [general], messages = [new Message { id = 120, peer_id = peer, date = activity }] },
            new Messages_ForumTopics { count = 5, topics = [general, proofs, new ForumTopic { id = 99, peer = other }], messages = [],
                flags = Messages_ForumTopics.Flags.order_by_create_date },
        };
        var requested = new List<TelegramForumCatalog.Cursor>();

        var result = await TelegramForumCatalog.ReadAsync(Channel, cursor =>
        {
            requested.Add(cursor);
            return Task.FromResult(pages[Math.Min(requested.Count - 1, 1)]);
        });

        CollectionAssert.AreEqual(new TelegramForumCatalog.Cursor[] { default, new(activity, 120, 1), new(proofs.date, 119, 71) },
            requested.ToArray());
        var topics = result.Cast<ForumTopicObservation>().ToArray();
        CollectionAssert.AreEqual(new[] { 1, 71 }, topics.Select(item => item.Topic.Id).ToArray());
        Assert.IsTrue(topics.All(item => item.Peer == Channel));
        Assert.AreEqual("Proofs", topics[1].Topic.Title);
        Assert.AreEqual(true, topics[1].Topic.Closed);
        Assert.AreEqual(true, topics[1].Topic.Pinned);
    }

    [TestMethod]
    public async Task ForumCatalogKeepsCapturedPagesWhenSourceMetadataBecomesUnavailable()
    {
        var topic = new ForumTopic { id = 71, top_message = 119, date = Start, title = "Proofs" };
        var first = new Messages_ForumTopics { count = 2, topics = [topic], messages = [],
            flags = Messages_ForumTopics.Flags.order_by_create_date };
        var unavailable = new TelegramCaptureUnavailableException(new DateTimeOffset(Start));
        var flood = new TelegramCaptureUnavailableException(new DateTimeOffset(Start), floodWait: true);

        var result = await TelegramForumCatalog.ReadAsync(Channel, cursor => cursor.TopicId == 0
            ? Task.FromResult(first) : Task.FromException<Messages_ForumTopics>(unavailable));

        Assert.AreEqual(71, ((ForumTopicObservation)result.Single()).Topic.Id);
        await Assert.ThrowsExactlyAsync<TelegramCaptureUnavailableException>(() => TelegramForumCatalog.ReadAsync(Channel,
            cursor => cursor.TopicId == 0 ? Task.FromResult(first) : Task.FromException<Messages_ForumTopics>(flood)));
    }

    [TestMethod]
    public void PinUpdatesKeepTheSourcePeerAndDistinguishUnpinsFromPinnedMessageFlags()
    {
        var peer = new PeerChat { chat_id = 30 };
        var updates = Mapper.MapUpdate(new UpdatePinnedMessages
        {
            peer = peer, pts = 15, pts_count = 1, flags = UpdatePinnedMessages.Flags.pinned, messages = [8, 9, 8],
        }, _ => null).Cast<PinObservation>().ToArray();
        CollectionAssert.AreEqual(new[] { 8, 9 }, updates.Select(update => update.MessageId).ToArray());
        Assert.IsTrue(updates.All(update => update.Pts == 15 && update.Pinned && update.Peer == new TelegramPeer(TelegramPeerKind.Group, 30)));
        var unpinned = (PinObservation)Mapper.MapUpdate(new UpdatePinnedChannelMessages
        {
            channel_id = Channel.Id, pts = 8, pts_count = 1, messages = [8],
        }, _ => null).Single();
        Assert.AreEqual(Channel, unpinned.Peer);
        Assert.IsFalse(unpinned.Pinned);
        var message = MakeMessage("Synthetic pin", 8, peer);
        message.flags |= Message.Flags.pinned;
        Assert.IsTrue(((MessageObservation)Mapper.MapMessage(message, null, _ => null)).State is PresentMessage { Pinned: true });
    }

    [TestMethod]
    public void ReactionUpdatesUseExplicitCountsAndKeepCustomEmojiFallbackText()
    {
        var peer = new PeerChat { chat_id = 30 };
        var message = MakeMessage("🙂 proof", 8, peer);
        message.entities = [new MessageEntityCustomEmoji { offset = 0, length = 2, document_id = long.MaxValue }];
        var first = (PresentMessage)((MessageObservation)Mapper.MapMessage(message, null, _ => null)).State;
        Assert.IsNull(first.Reactions);
        Assert.AreEqual(ArchivedTextKind.CustomEmoji, first.Entities.Single().Kind);
        Assert.AreEqual("9223372036854775807", first.Entities.Single().Value);
        Assert.AreEqual("🙂 proof", first.Body);
        message.reactions = new MessageReactions
        {
            results =
            [
                new ReactionCount { reaction = new ReactionCustomEmoji { document_id = long.MaxValue }, count = 2 },
                new ReactionCount { reaction = new ReactionEmoji { emoticon = "🙂" }, count = 1 },
            ],
        };
        var withCounts = (PresentMessage)((MessageObservation)Mapper.MapMessage(message, null, _ => null)).State;
        Assert.AreEqual(2, withCounts.Reactions?.Counts.Length);
        var withdrawn = new UpdateMessageReactions { peer = peer, msg_id = 8, reactions = new MessageReactions { results = [] } };
        var update = (ReactionObservation)Mapper.MapUpdate(withdrawn, _ => null).Single();
        Assert.IsEmpty(update.Reactions.Counts);
        Assert.AreEqual(new TelegramPeer(TelegramPeerKind.Group, 30), update.Peer);
        withdrawn.saved_peer_id = new PeerUser { user_id = 31 };
        Assert.IsInstanceOfType<OutsideMessageArchive>(Mapper.MapUpdate(withdrawn, _ => null).Single());
    }

    [TestMethod]
    public void CommonDifferencePreservesBothTransitionsAtOnePositionAndUnresolvedDeletion()
    {
        var response = new Updates_DifferenceSlice
        {
            intermediate_state = new Updates_State { pts = 15, qts = 0, seq = 4, date = Start.AddSeconds(1) },
            new_messages = [],
            new_encrypted_messages = [],
            other_updates =
            [
                new UpdateNewMessage { message = MakeMessage("Original", 8, new PeerChat { chat_id = 30 }), pts = 14, pts_count = 1 },
                new UpdateEditMessage { message = MakeMessage("Changed", 8, new PeerChat { chat_id = 30 }), pts = 14, pts_count = 1 },
                new UpdateDeleteMessages { messages = [8], pts = 15, pts_count = 1 },
            ],
            chats = [],
            users = [],
        };

        var page = new TelegramDifference(Mapper).Common(response, new TelegramCommonPosition(13, 0, 3, Start));
        Assert.AreEqual(15, page.Eligible?.Pts);
        Assert.IsTrue(page.More);
        var created = (MessageObservation)page.Inputs[0];
        var edited = (MessageObservation)page.Inputs[1];
        Assert.AreEqual(created.Transition, edited.Transition);
        Assert.IsFalse(created.SourceIdentity.AsSpan().SequenceEqual(edited.SourceIdentity.AsSpan()));
        Assert.IsTrue(page.Inputs[2] is UnresolvedCapture { Peer: null });
        Assert.IsNull(page.Coverage);
    }

    [TestMethod]
    public void CommonReplyCanCarrySeveralNewChannelMessagesAndAnUnrelatedUpdate()
    {
        // The live reply contained three channel messages, one with media, plus one other update.
        var peer = new PeerChannel { channel_id = Channel.Id };
        var attachment = MakeMessage("Synthetic attachment", 3, peer);
        attachment.media = new MessageMediaDocument
        {
            document = new Document { id = 100, access_hash = 12, dc_id = 4, file_reference = [10], size = 256,
                mime_type = "application/octet-stream", attributes = [new DocumentAttributeFilename { file_name = "sample.bin" }] },
        };
        var reply = new Updates_Difference
        {
            new_messages = [MakeMessage("Synthetic first post", 1, peer), MakeMessage("Synthetic second post", 2, peer), attachment],
            other_updates = [new UpdateConfig()],
            state = new Updates_State { pts = 15, date = Start.AddSeconds(1) },
        };

        var page = new TelegramDifference(Mapper).Common(reply, new TelegramCommonPosition(12, 0, 0, Start));
        Assert.AreEqual(15, page.Eligible?.Pts);
        var observations = page.Inputs.OfType<MessageObservation>().ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, observations.Select(item => item.MessageId).ToArray());
        Assert.IsTrue(observations.All(item => item.Peer == Channel));
        Assert.IsTrue(observations[2].State is PresentMessage { Media.Length: 1 });
        Assert.IsTrue(page.Inputs[3] is OutsideMessageArchive);
    }

    [TestMethod]
    public void ChannelSnapshotDoesNotAdvanceThePositionAndKnownDeleteStaysScoped()
    {
        var reply = new Updates_ChannelDifferenceTooLong
        {
            messages = [MakeMessage("Surviving snapshot", 8, new PeerChannel { channel_id = Channel.Id })],
            chats = [], users = [],
        };
        var replies = new TelegramDifference(Mapper);
        var snapshot = replies.Channel(reply, Channel, 11);
        Assert.IsNull(snapshot.Eligible);
        Assert.AreEqual(CaptureCoverage.Unverified, snapshot.Coverage);
        Assert.IsTrue(snapshot.Inputs.Single() is MessageObservation { Transition: null });

        var page = replies.Channel(new Updates_ChannelDifference
        {
            pts = 12,
            other_updates = [new UpdateDeleteChannelMessages { channel_id = Channel.Id, messages = [8], pts = 12, pts_count = 1 }],
            new_messages = [], users = [], chats = [],
        }, Channel, 11);
        Assert.AreEqual(12, page.Eligible);
        Assert.IsTrue(page.Inputs.Single() is MessageObservation { State: DeletedMessage } deleted &&
            deleted.Peer == Channel && deleted.Transition == new SourceTransition(Channel.Id, 12));
    }

    [TestMethod]
    public void RenewalOfTheSameDocumentLeavesMessageIdentityStable()
    {
        var message = MakeMessage("Contains a synthetic file", 8, new PeerChannel { channel_id = Channel.Id });
        var document = new Document { id = 100, access_hash = 12, dc_id = 4, file_reference = [10], size = 256,
            mime_type = "application/octet-stream", attributes = [new DocumentAttributeFilename { file_name = "sample.bin" }] };
        message.media = new MessageMediaDocument { document = document };
        var mapper = new TelegramObservationMapper((_, bytes) => ImmutableArray.Create(bytes));
        var before = (MessageObservation)mapper.MapMessage(message, new SourceTransition(Channel.Id, 12), _ => null);
        document.file_reference = [11, 20];
        var after = (MessageObservation)mapper.MapMessage(message, new SourceTransition(Channel.Id, 12), _ => null);
        Assert.IsTrue(before.SourceIdentity.AsSpan().SequenceEqual(after.SourceIdentity.AsSpan()));
        var beforeMedia = ((PresentMessage)before.State).Media.Single();
        var afterMedia = ((PresentMessage)after.State).Media.Single();
        Assert.IsFalse(beforeMedia.ProtectedLocator.AsSpan().SequenceEqual(afterMedia.ProtectedLocator.AsSpan()));
        Assert.AreEqual(100L, afterMedia.SourceId);
        document.id = 101;
        var replaced = (MessageObservation)mapper.MapMessage(message, new SourceTransition(Channel.Id, 12), _ => null);
        Assert.IsFalse(replaced.SourceIdentity.AsSpan().SequenceEqual(after.SourceIdentity.AsSpan()));
    }

    [TestMethod]
    public void CheckpointRoundTripPreservesIndependentPositionsAndHoles()
    {
        var bytes = ImmutableArray.Create("""
            {"version":1,"eligible":{"pts":103,"qts":14,"date":1700000000,"seq":63,
              "channels":[{"id":9001,"pts":337},{"id":9002,"pts":737}]},
              "common_hole":true,"secondary_hole":false,"channel_holes":[9002]}
            """u8.ToArray());
        var checkpoint = TelegramReceiveCheckpoint.Read(bytes);
        var again = TelegramReceiveCheckpoint.Read(checkpoint.Write());
        Assert.AreEqual(new TelegramCommonPosition(103, 14, 63, DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime), again.Common);
        Assert.AreEqual(337, again.Channels[9001]);
        Assert.AreEqual(737, again.Channels[9002]);
        Assert.IsTrue(again.CommonHole);
        Assert.IsFalse(again.SecondaryHole);
        Assert.IsTrue(again.ChannelHoles.SetEquals([9002]));
        Assert.ThrowsExactly<InvalidDataException>(() => TelegramReceiveCheckpoint.Read([6]));
    }

    [TestMethod]
    [DataRow(7)]
    [DataRow(9)]
    public void HistoryMapsFullChannelPagesWithTheObservedMediaMix(int mediaMessages)
    {
        const int pageSize = 64;
        var peer = new PeerChannel { channel_id = Channel.Id };
        // The trial produced 64-entry history replies with these media counts.
        var messages = Enumerable.Range(1, pageSize).Reverse().Select(id =>
        {
            var message = MakeMessage("Synthetic history entry", id, peer);
            if (id <= mediaMessages)
                message.media = new MessageMediaDocument
                {
                    document = new Document
                    {
                        id = 1000 + id, access_hash = 1, dc_id = 2, file_reference = [3], size = 256,
                        mime_type = "application/octet-stream", attributes = [new DocumentAttributeFilename { file_name = "sample.bin" }],
                    },
                };
            return (MessageBase)message;
        }).ToArray();

        var reply = new Messages_ChannelMessages { messages = messages, users = [], chats = [] };
        var page = new TelegramHistory(Mapper).Map(new TelegramHistoryRequest(Channel, Before: 0, UpperBound: 0), reply);
        Assert.AreEqual(pageSize, page.UpperBound);
        Assert.AreEqual(1, page.NextBefore);
        Assert.HasCount(pageSize, page.Inputs);
        Assert.AreEqual(mediaMessages, page.Inputs.OfType<MessageObservation>()
            .Count(input => input.State is PresentMessage { Media.Length: 1 }));
    }

    [TestMethod]
    public void HistoryKeepsAnUpperBoundAndRejectsARepeatedPage()
    {
        var history = new TelegramHistory(Mapper);
        var requested = new TelegramHistoryRequest(Channel, Before: 0, UpperBound: 0);
        var first = history.Map(requested, new Messages_ChannelMessages
        {
            messages = [MakeMessage("Newest", 12, new PeerChannel { channel_id = Channel.Id }),
                MakeMessage("Older", 8, new PeerChannel { channel_id = Channel.Id })],
        });
        Assert.AreEqual(12, first.UpperBound);
        Assert.AreEqual(8, first.NextBefore);
        Assert.IsTrue(first.Inputs.All(input => input is MessageObservation { Transition: null }));

        var next = new TelegramHistoryRequest(Channel, first.NextBefore, first.UpperBound);
        Assert.ThrowsExactly<InvalidDataException>(() => history.Map(next, new Messages_ChannelMessages
        {
            messages = [MakeMessage("Repeated", 8, new PeerChannel { channel_id = Channel.Id })],
        }));
        var finished = history.Map(next, new Messages_ChannelMessages { messages = [] });
        Assert.AreEqual(0, finished.NextBefore);
        Assert.AreEqual(first.UpperBound, finished.UpperBound);
    }

    [TestMethod]
    public void ForumHistoryMapsOnlyTopicMetadataForTheRequestedChat()
    {
        var channel = new PeerChannel { channel_id = Channel.Id };
        var page = new TelegramHistory(Mapper).Map(new TelegramHistoryRequest(Channel, Before: 15, UpperBound: 20),
            new Messages_ChannelMessages
            {
                messages = [MakeMessage("Synthetic older proof", 10, channel)],
                topics = [new ForumTopic { id = 71, peer = channel, title = "Proofs", flags = ForumTopic.Flags.short_ },
                    new ForumTopic { id = 72, peer = new PeerChannel { channel_id = Channel.Id + 1 } }],
            });

        Assert.AreEqual(10, page.NextBefore);
        Assert.AreEqual(10, ((MessageObservation)page.Inputs.Single()).MessageId);
        Assert.AreEqual(new CapturedForumTopic(71, "Proofs", IconColor: 0, Emoji: 0, Closed: false), page.Topics.Single());
    }

    private static Message MakeMessage(string body, int id, Peer peer) => new() { id = id, peer_id = peer, message = body, date = Start };
}
