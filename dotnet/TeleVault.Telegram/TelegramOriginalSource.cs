using System.Collections.Immutable;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramOriginalChunk(byte[] Bytes, bool Complete, ImmutableArray<byte> ProtectedReference, string? DisplayAlt = null);

internal sealed class TelegramOriginalUnavailableException() : InvalidOperationException("The intended Telegram original is unavailable.");

internal sealed class TelegramOriginalAmbiguousException() : InvalidOperationException("Telegram could not confirm the intended original.");

internal sealed class TelegramOriginalChatAccessDeniedException() : InvalidOperationException("The Telegram account cannot read the source chat.");

internal sealed class TelegramOriginalChatAccessUnconfirmedException() : InvalidOperationException("Telegram could not confirm chat access.");

internal sealed class TelegramOriginalReferenceInvalidException() : InvalidOperationException("The archived Telegram reference could not be decoded.");

internal sealed class TelegramOriginalSizeLimitException() : InvalidOperationException("The original exceeds the Telegram web-file size limit.");

internal interface ITelegramOriginalSource
{
    Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset);
}

internal interface ITelegramChatAccessSource
{
    TelegramChatReadAccess KnownChatReadAccess(TelegramPeer peer);
    T UseKnownChatReadAccess<T>(TelegramPeer peer, Func<TelegramChatReadAccess, T> use) => use(KnownChatReadAccess(peer));
    T UseLatestChatReadAccess<T>(TelegramPeer peer, Func<TelegramChatReadAccess, T> use) => UseKnownChatReadAccess(peer, use);
    Task<TelegramChatReadAccess> RefreshChatReadAccessAsync(TelegramPeer peer, ImmutableArray<byte> protectedPeers);
}
