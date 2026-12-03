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

internal enum TelegramCaptureFailureKind { SourceRequest, ClientConnection, PeerAccess, LocalSession, ClientSessionWrite }
internal enum TelegramRetryScope { Account, OriginalTransfer }

internal sealed class TelegramCaptureUnavailableException(DateTimeOffset retryAt, bool floodWait = false,
    DiagnosticPhase? phase = null, int? rpcCode = null, TelegramRpcReason? rpcReason = null,
    TelegramCaptureFailureKind kind = TelegramCaptureFailureKind.SourceRequest,
    TelegramRetryScope retryScope = TelegramRetryScope.Account) : IOException("Telegram capture is unavailable.")
{
    internal DateTimeOffset RetryAt { get; } = retryAt;
    internal bool FloodWait { get; } = floodWait;
    internal DiagnosticPhase? Phase { get; } = phase;
    internal int? RpcCode { get; } = rpcCode;
    internal TelegramRpcReason? RpcReason { get; } = rpcReason;
    internal TelegramCaptureFailureKind Kind { get; } = kind;
    internal TelegramRetryScope RetryScope { get; } = retryScope;
}

internal sealed class TelegramSourceAuthorizationLostException() : IOException("The Telegram account requires a fresh sign-in.");

/// <summary>Fetches from the committed position and publishes the entire page in one archive transaction.</summary>
