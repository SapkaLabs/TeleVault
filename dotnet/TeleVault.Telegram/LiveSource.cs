using System.Collections.Immutable;
using System.Diagnostics;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal interface ITelegramLiveSource
{
    Task<TelegramCommonPosition> ReadCommonPositionAsync();
    Task<TelegramDifferencePage<TelegramCommonPosition>> ReadCommonDifferenceAsync(TelegramCommonPosition saved);
    Task<TelegramChannelRead?> ReadChannelAsync(TelegramPeer channel, int? saved, ImmutableArray<byte> peers);
}

internal interface ITelegramFolderSource
{
    Task RefreshFoldersAsync(DateTimeOffset now, Func<TelegramFolderPage, bool> publish);
}

internal sealed record TelegramChannelRead(TelegramDifferencePage<int> Page, ImmutableArray<byte> ProtectedPeers);

internal sealed class TelegramCaptureUnavailableException(DateTimeOffset retryAt, bool floodWait = false) : IOException("Telegram live capture is unavailable.")
{
    internal DateTimeOffset RetryAt { get; } = retryAt;
    internal bool FloodWait { get; } = floodWait;
}

internal sealed class TelegramSourceAuthorizationLostException() : IOException("The Telegram account requires a fresh sign-in.");

/// <summary>Fetches from the committed position and publishes the entire page in one archive transaction.</summary>
