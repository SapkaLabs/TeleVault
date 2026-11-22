namespace TeleVault.Worker.Telegram;

internal enum TelegramCodeDelivery { Telegram, Sms, Call }

internal sealed record TelegramCodePrompt(
    TelegramCodeDelivery Delivery, int Digits, TelegramCodeDelivery? NextDelivery, DateTimeOffset? ResendAt);

internal enum TelegramLoginProblem
{
    InvalidCode, CodeExpired, WrongPassword, UnsupportedChallenge, ServiceUnavailable,
    OutcomeUnknown, FreshLoginRequired, IdentityMismatch, RevocationUnconfirmed, Wait,
}
