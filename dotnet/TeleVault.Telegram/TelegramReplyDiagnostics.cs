using System.Collections.Immutable;
using TL;
using static TeleVault.Worker.TelegramReplyItem;

namespace TeleVault.Worker.Telegram;

/// <summary>Summarizes decoded WTelegram replies without retaining payload values or source identifiers.</summary>
internal static class TelegramReplyDiagnostics
{
    internal static void Dialogs(WorkerDiagnostics diagnostics, Messages_DialogsBase reply)
    {
        var counts = new Counts();
        if (reply is Messages_Dialogs page)
        {
            counts.Add(TelegramReplyItem.Dialogs, page.Dialogs?.Length ?? 0);
            counts.Add(TopMessages, page.Messages?.Length ?? 0);
            foreach (var dialog in page.Dialogs ?? [])
            {
                if (dialog is Dialog item)
                {
                    counts.Add(item.Peer switch { PeerUser => People, PeerChat => Groups, PeerChannel => Channels, _ => UnknownPeers });
                    if ((item.flags & Dialog.Flags.pinned) != 0)
                        counts.Add(PinnedDialogs);
                }
                else if (dialog is DialogFolder)
                    counts.Add(DialogFolders);
            }
        }
        var kind = reply switch
        {
            Messages_DialogsSlice => TelegramReplyKind.DialogsSlice,
            Messages_Dialogs => TelegramReplyKind.Dialogs,
            Messages_DialogsNotModified => TelegramReplyKind.DialogsNotModified,
            _ => TelegramReplyKind.Unrecognized,
        };
        counts.Write(diagnostics, kind);
    }

    internal static void Common(WorkerDiagnostics diagnostics, Updates_DifferenceBase reply)
    {
        if (reply is Updates_DifferenceEmpty)
            return;

        var counts = new Counts();
        var kind = reply switch
        {
            Updates_DifferenceSlice => TelegramReplyKind.CommonSlice,
            Updates_Difference => TelegramReplyKind.CommonDifference,
            Updates_DifferenceTooLong => TelegramReplyKind.CommonGap,
            _ => TelegramReplyKind.Unrecognized,
        };
        if (reply is Updates_Difference or Updates_DifferenceSlice)
        {
            counts.Messages(reply.NewMessages, NewMessages);
            counts.Updates(reply.OtherUpdates);
            counts.Add(EncryptedMessages, reply.NewEncryptedMessages?.Length ?? 0);
        }
        counts.Write(diagnostics, kind);
    }

    internal static void Channel(WorkerDiagnostics diagnostics, Updates_ChannelDifferenceBase reply)
    {
        if (reply is Updates_ChannelDifferenceEmpty)
            return;

        var counts = new Counts();
        var kind = TelegramReplyKind.Unrecognized;
        if (reply is Updates_ChannelDifference page)
        {
            kind = TelegramReplyKind.ChannelDifference;
            counts.Messages(page.NewMessages, NewMessages);
            counts.Updates(page.OtherUpdates);
        }
        else if (reply is Updates_ChannelDifferenceTooLong snapshot)
        {
            kind = TelegramReplyKind.ChannelSnapshot;
            counts.Messages(snapshot.messages, SnapshotMessages);
        }
        counts.Write(diagnostics, kind);
    }

    internal static void History(WorkerDiagnostics diagnostics, Messages_MessagesBase reply)
    {
        var counts = new Counts();
        var kind = reply switch
        {
            Messages_MessagesSlice => TelegramReplyKind.HistorySlice,
            Messages_Messages => TelegramReplyKind.History,
            Messages_ChannelMessages => TelegramReplyKind.ChannelHistory,
            _ => TelegramReplyKind.Unrecognized,
        };
        if (kind != TelegramReplyKind.Unrecognized)
            counts.Messages(reply.Messages, HistoryMessages);
        counts.Write(diagnostics, kind);
    }

    private sealed class Counts
    {
        private readonly ImmutableDictionary<TelegramReplyItem, int>.Builder _counts =
            ImmutableDictionary.CreateBuilder<TelegramReplyItem, int>();

        internal void Add(TelegramReplyItem name, int value = 1)
        {
            if (value > 0)
                _counts[name] = _counts.TryGetValue(name, out int previous) ? previous + value : value;
        }

        internal void Messages(MessageBase[]? messages, TelegramReplyItem kind)
        {
            foreach (var message in messages ?? [])
                Message(message, kind);
        }

        internal void Updates(Update[]? updates)
        {
            foreach (var update in updates ?? [])
            {
                switch (update)
                {
                    case UpdateNewMessage item: Message(item.message, NewMessages); break;
                    case UpdateEditMessage item: Message(item.message, EditedMessages); break;
                    case UpdateDeleteMessages item: Add(DeletedMessages, item.messages?.Length ?? 0); break;
                    default: Add(OtherUpdates); break;
                }
            }
        }

        private void Message(MessageBase? message, TelegramReplyItem kind)
        {
            Add(kind);
            Add(message?.Peer switch
            {
                PeerUser => PrivateMessages,
                PeerChat => GroupMessages,
                PeerChannel => ChannelMessages,
                _ => UnknownPeers,
            });
            if (message is Message { media: not null })
                Add(MediaMessages);
            if (message is MessageService)
                Add(ServiceMessages);
        }

        internal void Write(WorkerDiagnostics diagnostics, TelegramReplyKind kind) =>
            diagnostics.Write(new(DiagnosticLevel.Debug, DiagnosticComponent.WTelegram, DiagnosticEvent.LibraryReplyShape,
                ReplyShape: new(kind, _counts.ToImmutable())));
    }
}
