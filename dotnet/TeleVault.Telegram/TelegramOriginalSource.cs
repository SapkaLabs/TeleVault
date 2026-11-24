using System.Collections.Immutable;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramOriginalChunk(byte[] Bytes, bool Complete, ImmutableArray<byte> ProtectedReference, string? DisplayAlt = null);

internal sealed class TelegramOriginalUnavailableException() : InvalidOperationException("The intended Telegram original is unavailable.");

internal interface ITelegramOriginalSource
{
    Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset);
}
