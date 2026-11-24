using System.Collections.Immutable;

namespace TeleVault.Worker;

internal enum TelegramReplyKind
{
    Dialogs, DialogsSlice, DialogsNotModified, CommonDifference, CommonSlice, CommonGap,
    ChannelDifference, ChannelSnapshot, History, ChannelHistory, HistorySlice, Unrecognized
}

internal enum TelegramReplyItem
{
    Dialogs, PinnedDialogs, DialogFolders, People, Groups, Channels, TopMessages,
    NewMessages, HistoryMessages, SnapshotMessages, EditedMessages, DeletedMessages, EncryptedMessages,
    OtherUpdates, PrivateMessages, GroupMessages, ChannelMessages, UnknownPeers, MediaMessages, ServiceMessages
}

internal sealed record TelegramReplyShape(TelegramReplyKind Kind, ImmutableDictionary<TelegramReplyItem, int> Counts);
