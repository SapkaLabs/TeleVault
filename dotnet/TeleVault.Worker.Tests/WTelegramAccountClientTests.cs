using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TeleVault.Worker.Storage;
using TeleVault.Worker.Telegram;
using TL;
using WTelegram;

namespace TeleVault.Worker.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public sealed class WTelegramAccountClientTests
{
    [TestMethod]
    public void LibraryCallbackRecordsDialogAndTransportEventsWithoutKeepingRawText()
    {
        RuntimeHelpers.RunClassConstructor(typeof(WTelegramAccountClient).TypeHandle);
        var sink = new LibraryLogSink();
        Guid run = Guid.NewGuid();
        using (new WTelegramLibraryLog(new WorkerDiagnostics(run, sink)))
        {
            Helpers.Log(2, "Connecting to synthetic-address...");
            Helpers.Log(1, "2>Sending   Messages_GetDialogs                     #88FF");
            Helpers.Log(1, "             → Messages_DialogsSlice                 #88FF");
            Helpers.Log(4, "             → RpcError 420 FLOOD_WAIT_19            #88FF");
            Helpers.Log(4, "-2>          → RpcError -503 BadMsgNotification 33 synthetic detail");
            Helpers.Log(4, "-2>          → RpcError 400 UNKNOWN_SYNTHETIC_REASON");
            Helpers.Log(4, "-2>          → RpcError -503 Timedout #88FF");
            Helpers.Log(2, "-2>Disposing the client");
            Helpers.Log(4, "SocketException ConnectionReset (10054): synthetic details");
            Helpers.Log(3, "Mismatched phone_number (synthetic private detail)");
        }
        Helpers.Log(2, "Connecting to synthetic-address after stop...");

        CollectionAssert.AreEqual(new[]
        {
            DiagnosticEvent.LibraryConnecting,
            DiagnosticEvent.LibraryDialogsRequested,
            DiagnosticEvent.LibraryDialogsSliceReceived,
            DiagnosticEvent.LibraryRpcError,
            DiagnosticEvent.LibraryRpcError,
            DiagnosticEvent.LibraryRpcError,
            DiagnosticEvent.LibraryRpcError,
            DiagnosticEvent.LibraryDisposing,
            DiagnosticEvent.LibrarySocketError
        }, sink.Events.Select(item => item.Entry.Event).ToArray());
        Assert.IsTrue(sink.Events.All(item => item.Run == run && item.Entry.Component == DiagnosticComponent.WTelegram));
        Assert.AreEqual(420, sink.Events[3].Entry.RpcCode);
        Assert.AreEqual(19, sink.Events[3].Entry.RetryAfterSeconds);
        Assert.AreEqual(TelegramRpcReason.FloodWait, sink.Events[3].Entry.RpcReason);
        Assert.AreEqual(-503, sink.Events[4].Entry.RpcCode);
        Assert.AreEqual(TelegramRpcReason.SequenceTooHigh, sink.Events[4].Entry.RpcReason);
        Assert.IsNull(sink.Events[5].Entry.RpcReason);
        Assert.AreEqual(TelegramRpcReason.RpcTimeout, sink.Events[6].Entry.RpcReason);
    }

    [TestMethod]
    public void RepeatedSdkWarningsKeepTheirCountsAcrossAlternatingCategories()
    {
        RuntimeHelpers.RunClassConstructor(typeof(WTelegramAccountClient).TypeHandle);
        var sink = new LibraryLogSink();
        using (new WTelegramLibraryLog(new WorkerDiagnostics(Guid.NewGuid(), sink)))
        {
            for (int index = 0; index < 25; index++)
            {
                Helpers.Log(4, "SocketException ConnectionReset (10054): synthetic details");
                Helpers.Log(4, "→ RpcError -503 Timedout synthetic detail");
            }
            Assert.HasCount(2, sink.Events);
        }
        Assert.HasCount(4, sink.Events);
        foreach (var episode in sink.Events.GroupBy(item => item.Entry.Operation))
        {
            var samples = episode.Select(item => item.Entry).ToArray();
            Assert.HasCount(2, samples);
            Assert.AreEqual(1L, samples[0].Count);
            Assert.AreEqual(25L, samples[1].Count);
            Assert.AreEqual(samples[0].FirstOccurredAt, samples[1].FirstOccurredAt);
            Assert.IsTrue(samples[1].LastOccurredAt >= samples[0].LastOccurredAt);
        }
    }

    [TestMethod]
    public async Task FileMigrationRetriesTheReadOnTheReportedDataCenter()
    {
        List<int> calls = [];
        byte[] expected = [1, 2, 3];
        var result = await WTelegramAccountClient.ReadFileWithMigrationAsync(2, dc =>
        {
            calls.Add(dc);
            return dc == 2 ? Task.FromException<byte[]?>(new RpcException(303, "FILE_MIGRATE_X", 4))
                : Task.FromResult<byte[]?>(expected);
        });
        CollectionAssert.AreEqual(new[] { 2, 4 }, calls);
        Assert.AreEqual(4, result.DataCenter);
        CollectionAssert.AreEqual(expected, result.Bytes);
    }

    [TestMethod]
    public async Task FileMigrationCannotLoop()
    {
        List<int> calls = [];
        await Assert.ThrowsExactlyAsync<RpcException>(() => WTelegramAccountClient.ReadFileWithMigrationAsync(2, dc =>
        {
            calls.Add(dc);
            return Task.FromException<byte[]?>(new RpcException(303, "FILE_MIGRATE_X", dc == 2 ? 4 : 2));
        }));
        CollectionAssert.AreEqual(new[] { 2, 4 }, calls);
    }

    [TestMethod]
    [DataRow(400, "MESSAGE_ID_INVALID")]
    [DataRow(400, "MSG_ID_INVALID")]
    public async Task InvalidMessageIdsDoNotProveDeletionDuringOriginalRefresh(int code, string reason)
    {
        await Assert.ThrowsExactlyAsync<TelegramOriginalAmbiguousException>(() =>
            WTelegramAccountClient.ReadOriginalSourceReplyAsync(() => Task.FromException<int>(new RpcException(code, reason))));
        await Assert.ThrowsExactlyAsync<RpcException>(() =>
            WTelegramAccountClient.ReadOriginalSourceReplyAsync(() => Task.FromException<int>(new RpcException(500, "INTERNAL"))));
    }

    [TestMethod]
    public async Task ScopedChannelDenialAndReadablePublicNonmembershipAreDistinct()
    {
        await Assert.ThrowsExactlyAsync<TelegramOriginalChatAccessDeniedException>(() =>
            WTelegramAccountClient.ReadOriginalSourceReplyAsync(() => Task.FromException<int>(new RpcException(406, "CHANNEL_PRIVATE"))));
        var peer = new TelegramPeer(TelegramPeerKind.Channel, 921);
        var allowed = new Channel { id = peer.Id, flags = Channel.Flags.left, username = "synthetic_channel" };
        var forbidden = new ChannelForbidden { id = peer.Id };
        Assert.AreEqual(TelegramChatReadAccess.Readable, WTelegramAccountClient.ReadChatAccessReply(peer,
            new Messages_ChannelMessages { messages = [], users = [], chats = new() { [peer.Id] = allowed } }));
        Assert.AreEqual(TelegramChatReadAccess.Denied, WTelegramAccountClient.ReadChatAccessReply(peer,
            new Messages_ChannelMessages { messages = [], users = [], chats = new() { [peer.Id] = forbidden } }));
    }

    [TestMethod]
    public void OriginalRefreshDeclinesEmptyAndAmbiguousMessageReplies()
    {
        var target = new TelegramPeer(TelegramPeerKind.Channel, 921);
        var row = new Message { id = 42, peer_id = new PeerChannel { channel_id = target.Id } };
        bool readable = false;
        Assert.AreSame(row, WTelegramAccountClient.ReadOriginalRefreshMessage(new Messages_Messages { messages = [row] }, target, 42));
        Assert.ThrowsExactly<TelegramOriginalAmbiguousException>(() =>
            WTelegramAccountClient.ReadOriginalRefreshMessage(new Messages_MessagesNotModified(), target, 42));
        Assert.ThrowsExactly<TelegramOriginalAmbiguousException>(() =>
            WTelegramAccountClient.ReadOriginalRefreshMessage(new Messages_Messages { messages = [row, row] }, target, 42));
        Assert.ThrowsExactly<TelegramOriginalUnavailableException>(() =>
            WTelegramAccountClient.ReadOriginalRefreshMessage(new Messages_ChannelMessages
            {
                messages = [new MessageEmpty { id = 42, peer_id = row.peer_id }],
            }, target, 42, () => readable = true));
        Assert.IsTrue(readable);
        Assert.ThrowsExactly<TelegramOriginalChatAccessDeniedException>(() =>
            WTelegramAccountClient.ReadOriginalRefreshMessage(new Messages_ChannelMessages
            {
                messages = [new MessageEmpty { id = 42, peer_id = row.peer_id }],
                chats = new() { [target.Id] = new ChannelForbidden { id = target.Id } },
            }, target, 42));
    }

    [TestMethod]
    public void FileChannelPrivateRequiresScopedAccessEvidence()
    {
        Assert.IsTrue(WTelegramAccountClient.IsOriginalChatAccessFailure(new RpcException(400, "CHANNEL_PRIVATE")));
        Assert.IsFalse(WTelegramAccountClient.IsOriginalChatAccessFailure(new RpcException(400, "FILE_ID_INVALID")));
        Assert.IsInstanceOfType<TelegramOriginalChatAccessDeniedException>(
            WTelegramAccountClient.FileAccessFailure(TelegramChatReadAccess.Denied));
        Assert.IsInstanceOfType<TelegramOriginalChatAccessUnconfirmedException>(
            WTelegramAccountClient.FileAccessFailure(TelegramChatReadAccess.Unknown));
        Assert.IsInstanceOfType<TelegramOriginalAmbiguousException>(
            WTelegramAccountClient.FileAccessFailure(TelegramChatReadAccess.Readable));
    }

    [TestMethod]
    public void AccessRepliesCannotOverrideNewerEvidenceOrAnInvalidation()
    {
        var probe = new WTelegramAccountClient.ChatReadProbe();
        long older = probe.BeginRequest();
        long newer = probe.BeginRequest();
        Assert.AreEqual(TelegramChatReadAccess.Readable, probe.Observe(older, TelegramChatReadAccess.Readable));
        Assert.AreEqual(TelegramChatReadAccess.Denied, probe.Observe(newer, TelegramChatReadAccess.Denied));
        Assert.AreEqual(TelegramChatReadAccess.Denied, probe.Observe(older, TelegramChatReadAccess.Readable));
        probe.Invalidate();
        Assert.AreEqual(TelegramChatReadAccess.Unknown, probe.Observe(newer, TelegramChatReadAccess.Readable));
        Assert.AreEqual(TelegramChatReadAccess.Readable, probe.Observe(probe.BeginRequest(), TelegramChatReadAccess.Readable));
    }

    [TestMethod]
    public void ProbeExpiryDoesNotEraseAuthoritativeDenialForInFlightWork()
    {
        var clock = new ProbeClock();
        var probe = new WTelegramAccountClient.ChatReadProbe(clock);
        probe.Observe(probe.BeginRequest(), TelegramChatReadAccess.Denied);
        clock.Now += TimeSpan.FromSeconds(21);
        Assert.AreEqual(TelegramChatReadAccess.Unknown, probe.Read().Access);
        Assert.AreEqual(TelegramChatReadAccess.Denied, probe.UseLatest(access => access));
        probe.InvalidateEvidenceThrough(probe.BeginRequest());
        Assert.AreEqual(TelegramChatReadAccess.Denied, probe.UseLatest(access => access));
        probe.Invalidate();
        Assert.AreEqual(TelegramChatReadAccess.Unknown, probe.UseLatest(access => access));
    }

    private sealed class ProbeClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    public void DialogFolderListCanContainAnEmptyEntryAlongsideRealFolders()
    {
        DialogFilterBase folder = new DialogFilter
        {
            id = 7,
            title = new TextWithEntities { text = "Synthetic folder", entities = [] }
        };
        var folders = WTelegramAccountClient.ValidFolders([null, folder, new DialogFilter { id = 8 }, folder]);
        CollectionAssert.AreEqual(new[] { folder }, folders.ToArray());
        Assert.ThrowsExactly<InvalidDataException>(() => WTelegramAccountClient.ValidFolders(null));
    }

    private sealed class LibraryLogSink : IWorkerDiagnostics
    {
        internal List<(Guid Run, DiagnosticEntry Entry)> Events { get; } = [];

        public void Write(Guid run, DiagnosticEntry entry) => Events.Add((run, entry));
    }

    [TestMethod]
    public void DecodedRepliesProduceOnlyTypedShapeCounts()
    {
        var sink = new LibraryLogSink();
        var diagnostics = new WorkerDiagnostics(Guid.NewGuid(), sink);
        var person = new PeerUser { user_id = 9001 };
        var group = new PeerChat { chat_id = 9002 };
        var channel = new PeerChannel { channel_id = 9003 };
        TelegramReplyDiagnostics.Dialogs(diagnostics, new Messages_DialogsSlice
        {
            dialogs = [new Dialog { peer = person, flags = Dialog.Flags.pinned },
                new Dialog { peer = group }, new Dialog { peer = channel }, new DialogFolder()],
            messages = [new Message { id = 8001, peer_id = group, message = "synthetic top message" }],
        });
        TelegramReplyDiagnostics.Common(diagnostics, new Updates_DifferenceSlice
        {
            new_messages = [new Message { id = 8002, peer_id = person, message = "synthetic text" }],
            other_updates = [new UpdateNewMessage
                { message = new Message { id = 8003, peer_id = group, media = new MessageMediaPhoto() } }],
        });
        TelegramReplyDiagnostics.Channel(diagnostics, new Updates_ChannelDifference
        {
            new_messages = [new Message { id = 8004, peer_id = channel, message = "synthetic channel post" }],
            other_updates = [
                new UpdateEditChannelMessage { message = new Message { id = 8004, peer_id = channel } },
                new UpdateDeleteChannelMessages { messages = [8005, 8006] },
            ],
        });

        var replies = sink.Events.Select(item => item.Entry.ReplyShape!).ToArray();
        Assert.AreEqual(3, replies.Length);
        Assert.AreEqual(TelegramReplyKind.DialogsSlice, replies[0].Kind);
        Assert.AreEqual(4, replies[0].Counts[TelegramReplyItem.Dialogs]);
        Assert.AreEqual(1, replies[0].Counts[TelegramReplyItem.PinnedDialogs]);
        Assert.AreEqual(1, replies[0].Counts[TelegramReplyItem.DialogFolders]);
        Assert.AreEqual(1, replies[0].Counts[TelegramReplyItem.People]);
        Assert.AreEqual(1, replies[0].Counts[TelegramReplyItem.Groups]);
        Assert.AreEqual(1, replies[0].Counts[TelegramReplyItem.Channels]);
        Assert.AreEqual(2, replies[1].Counts[TelegramReplyItem.NewMessages]);
        Assert.AreEqual(1, replies[1].Counts[TelegramReplyItem.PrivateMessages]);
        Assert.AreEqual(1, replies[1].Counts[TelegramReplyItem.GroupMessages]);
        Assert.AreEqual(1, replies[1].Counts[TelegramReplyItem.MediaMessages]);
        Assert.AreEqual(1, replies[2].Counts[TelegramReplyItem.EditedMessages]);
        Assert.AreEqual(2, replies[2].Counts[TelegramReplyItem.DeletedMessages]);
        Assert.AreEqual(2, replies[2].Counts[TelegramReplyItem.ChannelMessages]);
    }

    [TestMethod]
    public void AdvertisesOnlyTelegramSuppliedResendTiming()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(100);
        var response = new Auth_SentCode
        {
            type = new Auth_SentCodeTypeApp { length = 5 },
            phone_code_hash = "synthetic-token",
            next_type = Auth_CodeType.Sms,
            timeout = 40,
            flags = Auth_SentCode.Flags.has_next_type | Auth_SentCode.Flags.has_timeout,
        };

        Assert.AreEqual(new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms,
            now.AddSeconds(40)), WTelegramAccountClient.ReadPrompt(response, now));

        response.flags = Auth_SentCode.Flags.has_next_type;
        Assert.AreEqual(new TelegramCodePrompt(TelegramCodeDelivery.Telegram, 5, TelegramCodeDelivery.Sms,
            null), WTelegramAccountClient.ReadPrompt(response, now));

        response.type = new Auth_SentCodeTypeEmailCode { length = 5 };
        Assert.IsNull(WTelegramAccountClient.ReadPrompt(response, now));
    }

    [TestMethod]
    public void ConvertsKnownRpcFailuresToSafeOutcomes()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(100);
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.InvalidCode),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(400, "PHONE_CODE_INVALID"), now));
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.WrongPassword),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(400, "PASSWORD_HASH_INVALID"), now));
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.Wait, now.AddSeconds(19)),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(420, "FLOOD_WAIT_X", 19), now));
        Assert.AreEqual(new TelegramLoginReply.Failed(TelegramLoginProblem.ServiceUnavailable),
            WTelegramAccountClient.ReadRpcFailure(new RpcException(500, "unrecognized detail"), now));
    }

    [TestMethod]
    public void DiscoveryFailuresKeepOnlyAllowlistedStatusAndSafeNumbers()
    {
        var wait = WTelegramAccountClient.ClassifyDiscoveryRpc(new RpcException(420, "FLOOD_WAIT_X", 19));
        Assert.AreEqual(TelegramDiscoveryProblem.RateLimited, wait.Problem);
        Assert.AreEqual(19, wait.RetryAfterSeconds);
        Assert.AreEqual(TelegramDiscoveryProblem.SessionExpired,
            WTelegramAccountClient.ClassifyDiscoveryRpc(new RpcException(401, "SESSION_REVOKED")).Problem);
        Assert.AreEqual(TelegramDiscoveryProblem.CursorUnavailable,
            WTelegramAccountClient.ClassifyDiscoveryRpc(new RpcException(400, "OFFSET_PEER_ID_INVALID")).Problem);
        var rejected = WTelegramAccountClient.ClassifyDiscoveryRpc(new RpcException(500, "synthetic private detail", 8123));
        Assert.AreEqual(TelegramDiscoveryProblem.RpcRejected, rejected.Problem);
        Assert.AreEqual(500, rejected.RpcCode);
        Assert.IsNull(rejected.RetryAfterSeconds);
        Assert.IsFalse(rejected.ToString().Contains("synthetic private detail", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DialogDiscoveryKeepsUsersAndGroupsWithTheSameNumericIdSeparate()
    {
        var response = new Messages_Dialogs
        {
            dialogs = [new Dialog { peer = new PeerUser { user_id = 123 } }, new Dialog { peer = new PeerChat { chat_id = 123 } }],
            users = new() { [123] = new User { id = 123, first_name = "Synthetic", last_name = "Discussion" } },
            chats = new() { [123] = new Chat { id = 123, title = "Synthetic Discussion", participants_count = 12 } },
        };
        var discovered = WTelegramAccountClient.ReadDiscoveredChats(response);
        CollectionAssert.AreEqual(new[]
        {
            new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.User, 123), "Synthetic Discussion", Archived: false),
            new DiscoveredTelegramChat(new TelegramPeer(TelegramPeerKind.Group, 123), "Synthetic Discussion", Archived: false, Participants: 12),
        }, discovered.ToArray());
    }

    [TestMethod]
    public void FolderRefreshReevaluatesExplicitAndDynamicMembership()
    {
        var now = DateTime.UnixEpoch.AddDays(1);
        var group = new Dialog { peer = new PeerChat { chat_id = 123 }, unread_count = 1 };
        var muted = new Dialog { peer = new PeerChat { chat_id = 124 }, unread_count = 1,
            notify_settings = new PeerNotifySettings { mute_until = now.AddMinutes(5) } };
        var person = new Dialog { peer = new PeerUser { user_id = 123 }, unread_count = 1 };
        var dialogs = new Messages_Dialogs
        {
            dialogs = [group, muted, person],
            chats = new() { [123] = new Chat { id = 123 }, [124] = new Chat { id = 124 } },
            users = new() { [123] = new User { id = 123 } },
        };
        var dynamic = new DialogFilter { id = 5, flags = DialogFilter.Flags.groups | DialogFilter.Flags.exclude_archived |
            DialogFilter.Flags.exclude_read | DialogFilter.Flags.exclude_muted };
        var explicitPeers = new DialogFilterChatlist { id = 8, include_peers = [new InputPeerUser(123, 456)], pinned_peers = [] };

        var initial = WTelegramAccountClient.ReadFolderMemberships(dialogs, [dynamic, explicitPeers], now);
        CollectionAssert.AreEqual(new[] { 5 }, initial[0].Folders.ToArray());
        Assert.IsEmpty(initial[1].Folders);
        CollectionAssert.AreEqual(new[] { 8 }, initial[2].Folders.ToArray());

        group.folder_id = 1;
        explicitPeers.include_peers = [new InputPeerChat(123)];
        var changed = WTelegramAccountClient.ReadFolderMemberships(dialogs, [explicitPeers, dynamic], now.AddMinutes(5));
        CollectionAssert.AreEqual(new[] { 8 }, changed[0].Folders.ToArray());
        CollectionAssert.AreEqual(new[] { 5 }, changed[1].Folders.ToArray());
        Assert.IsEmpty(changed[2].Folders);
    }

}
