using System.Collections.Immutable;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal enum TelegramChatReadAccess { Unknown, Readable, Denied }

internal sealed record TelegramOriginalRequest(TelegramPeer Peer, int Message, CapturedMediaKind Kind, long SourceId,
    long? Length, ImmutableArray<byte> ProtectedReference, ImmutableArray<byte> ProtectedPeers);
