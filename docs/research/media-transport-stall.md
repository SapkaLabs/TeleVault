# TeleVault media download stalls

Source review and local verification on 2026-11-26. The review covered WTelegramClient 4.4.11, Telegram Desktop export and ordinary downloads, TDLib, Telethon, and Telegram’s public protocol documentation.

## Confirmed retry loop

One alternate video rendition accounted for 1,796 of 1,813 archived media wait attempts in the snapshot. It was still in its first progress episode with zero bytes committed. The associated 5.1 MB primary video had already been verified. A SHA-256 comparison confirmed the primary video was byte-for-byte identical to the one in the Desktop export. TeleVault queues the primary document and the `alt_documents` Telegram returns. Desktop’s message export selects the primary document. [TeleVault media mapper](../../dotnet/TeleVault.Telegram/TelegramObservationMapper.cs) · [Desktop export media selection][desktop-selection]

Telegram returned `-503 Timeout` for the alternate rendition in the live probe. WTelegram retries the RPC once and TeleVault then defers the file for 60 seconds. Once eligible, the job regains its place near the head of the queue because selection sorts eligible jobs by ID. Failed transport attempts currently leave the retry budget unchanged. [RPC handling][wt-503] · [TeleVault timeout mapping](../../dotnet/TeleVault.Telegram/WTelegramAccountClient.Capture.cs) · [Media claim and deferral](../../dotnet/TeleVault.Data/ArchiveOperations.Media.cs) · [Job retry accounting](../../dotnet/TeleVault.Data/ArchiveOperations.Work.cs)

The temporary stage timings covered about 145 seconds. The table reports elapsed wall time, with values below one millisecond truncated to zero.

| Stage | Samples | Median | 95th percentile |
| --- | ---: | ---: | ---: |
| Per-data-center queue admission | 219 | <1 ms | <1 ms |
| Media client resolution, including connection work | 219 | 6 ms | 15 ms |
| Successful file RPC | 160 | 107 ms | 214 ms |
| Local staging and commit | 160 | 10 ms | 702 ms |

Two file requests each spent about 10.3 seconds inside the RPC before timing out. The run establishes the recurring failure and also shows occasional local commit overhead. The much slower earlier window lacked per-stage timing, so its successful turns and the full Desktop throughput difference remain unassigned. The normal build was restored and resumed committing media.

## What the source hypotheses explain

- **Deployed code.** The pre-relaunch `media-recovery` and post-relaunch `media-progress` packages have different assembly hashes and build metadata. Inspection of the published `TeleVault.Telegram.dll` files found an identical pre-metadata managed code region and matching downloader method bytes and signatures. The two packages carry byte-identical `WTelegramClient.dll` files. The positive-to-negative data-center change exists in the worktree diff against `HEAD`, which is a different baseline from the preceding deployed package.
- **Queue limits.** Telegram officially documents both `small_queue_max_active_operations_count` and `large_queue_max_active_operations_count` in the client configuration read through `help.getAppConfig`. The similarly named fields in `autoDownloadSettings` also exist. The probe saw effective limits of two and three and no measurable wait for admission. [Client configuration][tg-config] · [Auto-download settings][auto-dl] · [TeleVault queue configuration](../../dotnet/TeleVault.Telegram/WTelegramAccountClient.Originals.cs)
- **Media client resolution and reconnects.** The adapter calls `GetClientForDC(-dc)` each chunk. The SDK saves session state under a lock and acquires a semaphore during that call. TeleVault’s protected session writer flushes to disk. The SDK’s download helper resolves the media client once per file, so reuse is a valid optimization candidate. The measured client-resolution median was 6 ms, and the early slow window contained no `LibraryDisconnected`, `LibrarySocketError`, or `LibraryReactorError` events. The SDK’s five-second reconnect delay is a source finding, with no evidence linking it to those observed waits. [SDK client lookup][wt-getclient] · [SDK helper][wt-helper] · [Reconnect path][wt-altdc] · [Protected writer](../../dotnet/TeleVault.Telegram/ProtectedTelegramFile.cs)
- **Flood waits.** A media flood wait can gate all original downloads for the affected account and set the same runtime retry time used by capture and other bulk jobs. Later logs included some `420` replies. The persistent rendition failure reproduced as `-503`. [TeleVault media wait gate](../../dotnet/TeleVault.Telegram/WTelegramAccountClient.Originals.cs) · [Bulk worker](../../dotnet/TeleVault.Application/Accounts/TelegramAccounts.cs)

## Client comparison

- **Telegram Desktop export** wraps `upload.getFile` in `invokeWithTakeout`, uses a dedicated export media connection, and has one 128 KiB part request outstanding per file. The pinned export call sets its request flags to zero. **Ordinary Desktop downloads** use a separate adaptive per-data-center scheduler. [Takeout API][takeout] · [Desktop export request][desktop-request] · [Desktop scheduler][desktop-dl]
- **WTelegramClient** uses `upload.getFile` in its own helper, with two part slots by default and the ability to have multiple parts in flight for a seekable output. **TDLib** uses dedicated download query types and handles CDN redirects when enabled. **Telethon** borrows a data-center sender for an iterator, reads ordinary file parts sequentially, and has a timeout retry path. [WTelegram helper][wt-helper] · [TDLib downloader][tdlib] · [Telethon downloader][telethon]

The evidence supports a per-rendition retry policy that moves repeated no-progress failures out of active work for longer periods and preserves the original’s saved bytes. A backend or Takeout speed comparison should use identical file locators and offsets where the API permits, record the transfer stage separately, and vary one request or scheduling parameter per run.

[desktop-selection]: https://github.com/telegramdesktop/tdesktop/blob/1fdd0ea143accc8b5d917e95144cfc5f73e06395/Telegram/SourceFiles/export/data/export_data_types.cpp#L2237-L2247
[desktop-request]: https://github.com/telegramdesktop/tdesktop/blob/1fdd0ea143accc8b5d917e95144cfc5f73e06395/Telegram/SourceFiles/export/export_api_wrap.cpp#L715-L747
[desktop-dl]: https://github.com/telegramdesktop/tdesktop/blob/1fdd0ea143accc8b5d917e95144cfc5f73e06395/Telegram/SourceFiles/storage/download_manager_mtproto.cpp
[takeout]: https://core.telegram.org/api/takeout#downloading-files
[wt-503]: https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/Client.cs#L1568-L1572
[wt-getclient]: https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/Client.cs#L287-L324
[wt-helper]: https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/Client.Helpers.cs#L364-L416
[wt-altdc]: https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/Client.cs#L354-L377
[tg-config]: https://core.telegram.org/api/config#small-queue-max-active-operations-count
[auto-dl]: https://core.telegram.org/constructor/autoDownloadSettings
[tdlib]: https://github.com/tdlib/td/blob/master/td/telegram/files/FileDownloader.cpp#L139-L175
[telethon]: https://github.com/LonamiWebs/Telethon/blob/v1/telethon/client/downloads.py#L33-L108
