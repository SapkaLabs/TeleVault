namespace TeleVault.Worker.Telegram;

internal sealed class TelegramAccountConflictException() : InvalidOperationException(
    "This command is unavailable in the current Telegram account state.");
