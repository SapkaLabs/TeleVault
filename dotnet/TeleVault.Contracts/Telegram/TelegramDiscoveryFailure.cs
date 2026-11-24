namespace TeleVault.Worker.Telegram;

internal enum TelegramDiscoveryProblem
{
    SessionUnavailable, SessionExpired, SessionStorage, RateLimited, Transport, RpcRejected,
    ClientFailure, UnexpectedReply, CursorUnavailable, CatalogWrite
}

internal sealed class TelegramDiscoveryUnavailableException(
    TelegramDiscoveryProblem problem = TelegramDiscoveryProblem.ClientFailure,
    int? rpcCode = null, int? retryAfterSeconds = null) : IOException("Telegram chat discovery is unavailable.")
{
    internal TelegramDiscoveryProblem Problem { get; } = problem;
    internal int? RpcCode { get; } = rpcCode;
    internal int? RetryAfterSeconds { get; } = retryAfterSeconds;
}
