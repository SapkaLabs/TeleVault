using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed class TelegramApplicationRegistration
{
    internal TelegramApplicationRegistration(int apiId, string apiHash)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(apiId);
        ArgumentNullException.ThrowIfNull(apiHash);
        if (apiHash.Length != 32 || !apiHash.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Enter a 32-character Telegram application hash.", nameof(apiHash));

        ApiId = apiId;
        ApiHash = apiHash;
    }

    internal int ApiId { get; }
    internal string ApiHash { get; }
}

internal enum TelegramCodeDelivery { Telegram, Sms, Call }

internal sealed record TelegramCodePrompt(
    TelegramCodeDelivery Delivery, int Digits, TelegramCodeDelivery? NextDelivery, DateTimeOffset? ResendAt);

internal enum TelegramLoginProblem
{
    InvalidCode, CodeExpired, WrongPassword, UnsupportedChallenge, ServiceUnavailable,
    OutcomeUnknown, FreshLoginRequired, IdentityMismatch, RevocationUnconfirmed, Wait,
}

internal abstract record TelegramLoginReply
{
    internal sealed record Code(TelegramCodePrompt Prompt) : TelegramLoginReply;
    internal sealed record Password : TelegramLoginReply;
    internal sealed record Authorized(long TelegramUserId) : TelegramLoginReply;
    internal sealed record Revoked : TelegramLoginReply;
    internal sealed record Failed(TelegramLoginProblem Problem, DateTimeOffset? RetryAt = null) : TelegramLoginReply;
}

internal interface ITelegramAccountClient : IAsyncDisposable
{
    Task<TelegramLoginReply> SendCodeAsync(string phone);
    Task<TelegramLoginReply> ResendCodeAsync();
    Task<TelegramLoginReply> SubmitCodeAsync(string code);
    Task<TelegramLoginReply> SubmitPasswordAsync(string password);
    Task<TelegramLoginReply> VerifyAsync();
    Task<TelegramLoginReply> RevokeAsync(bool unconfirmedLogin);
    Task<bool> DiscoverAsync(bool restart, Func<IReadOnlyList<DiscoveredTelegramChat>, bool> publish);
}
