using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed record TelegramHistoryClaim(LiveCaptureAuthority Authority, long Job, long Attempt,
    TelegramHistoryRequest Request, bool Backfill);
