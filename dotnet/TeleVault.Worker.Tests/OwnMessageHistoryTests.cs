using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;

namespace TeleVault.Worker.Tests;

[TestClass]
public sealed class OwnMessageHistoryTests
{
    private const long Self = 601;
    private static readonly TelegramPeer Group = new(TelegramPeerKind.Channel, 701);
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2025-05-01T12:00:00Z");
    private static CancellationToken TestCancellation => CancellationToken.None;

    [TestMethod]
    public async Task OwnMessagePreviewUsesExplicitPeerAndSenderAndDoesNotStopAtShortPages()
    {
        var from = Start.ToUnixTimeSeconds();
        TL.Message Row(int id, long time) => new()
        {
            id = id, date = DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime, message = "Synthetic group message",
            peer_id = new PeerChannel { channel_id = Group.Id }, from_id = new PeerUser { user_id = Self },
        };
        var byAnotherUser = Row(12, from + 1);
        byAnotherUser.from_id = new PeerUser { user_id = Self + 1 };
        byAnotherUser.flags = TL.Message.Flags.out_;
        var byChannel = Row(11, from + 1);
        byChannel.from_id = new PeerChannel { channel_id = Group.Id };
        byChannel.flags = TL.Message.Flags.out_;
        var ambiguous = Row(10, from + 1);
        ambiguous.from_id = null;
        var forwarded = Row(9, from + 1);
        forwarded.fwd_from = new MessageFwdHeader();
        var bot = Row(8, from + 1);
        bot.via_bot_id = 777;
        var inAnotherGroup = Row(7, from);
        inAnotherGroup.peer_id = new PeerChannel { channel_id = Group.Id + 1 };
        var sameUntypedId = Row(6, from);
        sameUntypedId.peer_id = new PeerChat { chat_id = Group.Id };

        List<int> cursors = [];
        List<OwnMessageDiscoveryProgress> progress = [];
        var time = new OwnMessageWindow(OwnMessagePreviewMode.Range, from, from + 2, from + 2);
        var result = await TelegramOwnMessageHistory.ReadAsync(Group, Self, time, false, before =>
        {
            cursors.Add(before);
            return Task.FromResult<Messages_MessagesBase>(new Messages_Messages
            {
                messages = before switch
                {
                    0 => [Row(14, from + 2), Row(13, from + 1), byAnotherUser, byChannel, ambiguous, forwarded, bot,
                        inAnotherGroup, sameUntypedId, Row(5, from)],
                    5 => [Row(4, from), Row(3, from - 1)],
                    3 => [],
                    _ => throw new AssertFailedException("Unexpected cursor."),
                },
            });
        }, TestCancellation, progress.Add);

        var read = (OwnMessageSourcePreview.Read)result;
        CollectionAssert.AreEqual(new[] { 0, 5, 3 }, cursors);
        CollectionAssert.AreEqual(new[] { 13, 5, 4 }, read.Candidates.Select(item => item.Id).ToArray());
        CollectionAssert.AreEqual(new[] { new OwnMessageDiscoveryProgress(8, 2), new(10, 3) }, progress);
        Assert.AreEqual(OwnMessageCoverage.Interrupted, read.Coverage);
    }

    [TestMethod]
    public async Task OwnMessagePreviewFinishesAfterReadingAllMessagesAtTheInclusiveStart()
    {
        long from = Start.ToUnixTimeSeconds();
        var window = new OwnMessageWindow(OwnMessagePreviewMode.Now, from, from + 10, null);
        Message Row(int id, int seconds) => new()
        {
            id = id, date = Start.AddSeconds(seconds).UtcDateTime, message = "Synthetic recent message",
            peer_id = new PeerChannel { channel_id = Group.Id }, from_id = new PeerUser { user_id = Self },
        };
        var result = await TelegramOwnMessageHistory.ReadAsync(Group, Self, window, false, before =>
            Task.FromResult<Messages_MessagesBase>(new Messages_Messages
            {
                messages = before switch
                {
                    0 => [Row(6, 2), Row(5, 0)],
                    5 => [Row(4, 0), Row(3, -1)],
                    _ => throw new AssertFailedException("History before the requested start should not be read."),
                },
            }), TestCancellation);

        var read = Assert.IsInstanceOfType<OwnMessageSourcePreview.Read>(result);
        Assert.AreEqual(OwnMessageCoverage.AccessibleHistory, read.Coverage);
        CollectionAssert.AreEqual(new[] { 6, 5, 4 }, read.Candidates.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public async Task OwnMessagePreviewReportsUncertainCoverageWhenDatesMoveForwardDuringTheScan()
    {
        long from = Start.ToUnixTimeSeconds();
        var window = new OwnMessageWindow(OwnMessagePreviewMode.Range, from, from + 10, from + 10);
        Message Row(int id, int seconds) => new()
        {
            id = id, date = Start.AddSeconds(seconds).UtcDateTime, message = "Synthetic inconsistent history",
            peer_id = new PeerChannel { channel_id = Group.Id }, from_id = new PeerUser { user_id = Self },
        };
        var result = await TelegramOwnMessageHistory.ReadAsync(Group, Self, window, false, before =>
            Task.FromResult<Messages_MessagesBase>(new Messages_Messages
            {
                messages = before switch
                {
                    0 => [Row(6, 2), Row(5, 0)],
                    5 => [Row(4, 1), Row(3, -1)],
                    3 => [Row(2, 0)],
                    2 => [],
                    _ => throw new AssertFailedException("Unexpected cursor."),
                },
            }), TestCancellation);

        var read = Assert.IsInstanceOfType<OwnMessageSourcePreview.Read>(result);
        Assert.AreEqual(OwnMessageCoverage.Interrupted, read.Coverage);
        CollectionAssert.AreEqual(new[] { 6, 5, 4, 2 }, read.Candidates.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public async Task OwnMessagePreviewDistinguishesLimitedVisibilityAndAnInterruptedRead()
    {
        var window = OwnMessageWindow.Resolve(new OwnMessagePreviewSelection.All(), new PreviewClock(Start));
        var limited = await TelegramOwnMessageHistory.ReadAsync(Group, Self, window, true,
            _ => Task.FromResult<Messages_MessagesBase>(new Messages_Messages { messages = [] }), TestCancellation);
        Assert.AreEqual(OwnMessageCoverage.LimitedHistory, ((OwnMessageSourcePreview.Read)limited).Coverage);

        var item = new TL.Message
        {
            id = 1, date = Start.AddSeconds(-1).UtcDateTime, message = "Synthetic visible message",
            peer_id = new PeerChannel { channel_id = Group.Id }, from_id = new PeerUser { user_id = Self },
        };
        var interrupted = await TelegramOwnMessageHistory.ReadAsync(Group, Self, window, false, before => before == 0
            ? Task.FromResult<Messages_MessagesBase>(new Messages_Messages { messages = [item] })
            : throw new TelegramCaptureUnavailableException(Start.AddSeconds(15)), TestCancellation);
        var read = (OwnMessageSourcePreview.Read)interrupted;
        Assert.AreEqual(OwnMessageCoverage.Interrupted, read.Coverage);
        Assert.AreEqual(OwnMessagePreviewProblem.TelegramRefused, read.Problem);
        Assert.HasCount(1, read.Candidates);
    }

    [TestMethod]
    public async Task OwnMessageCountKeepsItsPlaceDuringFloodWaitAndCompletesSparseHistory()
    {
        var window = OwnMessageWindow.Resolve(new OwnMessagePreviewSelection.All(), new PreviewClock(Start));
        var clock = new AdvancingPreviewClock(Start);
        var retryAt = Start.AddSeconds(60);
        List<int> cursors = [];
        List<OwnMessageDiscoveryProgress> progress = [];
        var result = await TelegramOwnMessageHistory.ReadAsync(Group, Self, window, false, cursor =>
        {
            cursors.Add(cursor);
            if (cursors.Count == 18)
                throw new TelegramCaptureUnavailableException(retryAt, floodWait: true);
            int id = cursor == 0 ? 105 : cursor - 1;
            return Task.FromResult<Messages_MessagesBase>(new Messages_ChannelMessages
            {
                messages = id == 0 ? [] : [new Message
                {
                    id = id, date = Start.AddSeconds(-1).UtcDateTime, message = "Synthetic history",
                    peer_id = new PeerChannel { channel_id = Group.Id },
                    from_id = new PeerUser { user_id = id is 105 or 1 ? Self : Self + 1 },
                }],
            });
        }, TestCancellation, progress.Add, clock: clock);

        var read = Assert.IsInstanceOfType<OwnMessageSourcePreview.Read>(result);
        Assert.AreEqual(OwnMessageCoverage.AccessibleHistory, read.Coverage);
        Assert.AreEqual(retryAt, clock.GetUtcNow());
        Assert.AreEqual(cursors[17], cursors[18]);
        Assert.HasCount(107, cursors);
        Assert.AreEqual(new OwnMessageDiscoveryProgress(17, 1, retryAt), progress.Single(sample => sample.RetryAt.HasValue));
        CollectionAssert.AreEqual(new[] { 105, 1 }, read.Candidates.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OwnMessageCountReturnsTheServerDeadlineForFloodWaitOverSixtySeconds(bool afterPage)
    {
        var clock = new PreviewClock(Start);
        var window = OwnMessageWindow.Resolve(new OwnMessagePreviewSelection.All(), clock);
        var retryAt = Start.AddSeconds(61);
        var attempts = 0;
        var result = await TelegramOwnMessageHistory.ReadAsync(Group, Self, window, false, cursor =>
        {
            attempts++;
            if (!afterPage || cursor != 0)
                throw new TelegramCaptureUnavailableException(retryAt, floodWait: true);
            return Task.FromResult<Messages_MessagesBase>(new Messages_ChannelMessages
            {
                messages = [new Message
                {
                    id = 7, date = Start.AddSeconds(-1).UtcDateTime, message = "Synthetic history",
                    peer_id = new PeerChannel { channel_id = Group.Id },
                    from_id = new PeerUser { user_id = Self },
                }],
            });
        }, TestCancellation, clock: clock);

        Assert.AreEqual(retryAt, result.RetryAt);
        Assert.AreEqual(afterPage ? 2 : 1, attempts);
        if (afterPage)
        {
            var partial = Assert.IsInstanceOfType<OwnMessageSourcePreview.Read>(result);
            Assert.AreEqual(OwnMessageCoverage.Interrupted, partial.Coverage);
            Assert.AreEqual(OwnMessagePreviewProblem.TryAgainLater, partial.Problem);
            Assert.HasCount(1, partial.Candidates);
        }
        else
        {
            Assert.AreEqual(OwnMessagePreviewProblem.TryAgainLater,
                Assert.IsInstanceOfType<OwnMessageSourcePreview.Unavailable>(result).Problem);
        }
    }

    [TestMethod]
    public void OwnMessagePreviewFreezesAllAndNowBeforeTheCurrentSecondAndValidatesUtcRanges()
    {
        var clock = new PreviewClock(Start.AddMilliseconds(700));
        var all = OwnMessageWindow.Resolve(new OwnMessagePreviewSelection.All(), clock);
        var now = OwnMessageWindow.Resolve(new OwnMessagePreviewSelection.ThroughNow("2025-05-01T11:00:00Z"), clock);
        var range = OwnMessageWindow.Resolve(new OwnMessagePreviewSelection.Range("2025-05-01T11:00:00Z", "2025-05-01T12:00:01Z"), clock);
        Assert.AreEqual(Start.ToUnixTimeSeconds(), all.Before);
        Assert.AreEqual(all.Before, now.Before);
        Assert.AreEqual(all.Before, range.Before);
        Assert.AreEqual(all.Before + 1, range.RequestedTo);
        Assert.AreEqual(Start.AddHours(-1).ToUnixTimeSeconds(), now.From);
        Assert.ThrowsExactly<ArgumentException>(() => OwnMessageWindow.Resolve(
            new OwnMessagePreviewSelection.ThroughNow("2025-05-01T12:00:00Z"), clock));
        Assert.ThrowsExactly<ArgumentException>(() => OwnMessageWindow.Resolve(
            new OwnMessagePreviewSelection.ThroughNow("2025-05-01T11:00:00"), clock));
        Assert.ThrowsExactly<ArgumentException>(() => OwnMessageWindow.Resolve(
            new OwnMessagePreviewSelection.Range("2025-05-01T11:00:00Z", "2025-05-01T10:00:00Z"), clock));
    }

    private sealed class AdvancingPreviewClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(value =>
            {
                now += dueTime;
                callback(value);
            }, state, TimeSpan.Zero, period);
    }

    private sealed class PreviewClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
