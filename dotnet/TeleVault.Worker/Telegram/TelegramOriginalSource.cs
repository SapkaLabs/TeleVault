using System.Collections.Immutable;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramOriginalRequest(TelegramPeer Peer, int Message, CapturedMediaKind Kind, long SourceId,
    long? Length, ImmutableArray<byte> ProtectedReference, ImmutableArray<byte> ProtectedPeers);

internal sealed record TelegramOriginalChunk(byte[] Bytes, bool Complete, ImmutableArray<byte> ProtectedReference);

internal sealed class TelegramOriginalUnavailableException() : InvalidOperationException("The intended Telegram original is unavailable.");

internal interface ITelegramOriginalSource
{
    Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset);
}
