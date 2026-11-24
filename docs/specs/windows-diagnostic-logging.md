# Windows diagnostic logging

TeleVault uses Serilog and its rolling file sink. The owner selected Serilog on 2026-11-24 and chose one data directory for the application. Desktop Settings controls the diagnostic level and saves it in `config.json`. Development builds default to TRACE and stable builds default to INFO.

## Files and retention

The sink writes compact JSON Lines under `logs/` in the selected data directory. It rolls by local calendar day and at 64 MiB, retains up to 31 files and applies a seven-day age limit during file rotation. A record can cross the size threshold. Cleanup runs when the sink opens or rolls a file. Idle time can delay expiry. UTC event timestamps and launch IDs allow correlation across segments.

## Severity and privacy

The selectable levels are TRACE, DEBUG, INFO, WARN, ERROR and FATAL. Each record includes an event name, component, level, app version, build, launch ID and sequence number. Service runs and operations carry their own correlation IDs. Telegram discovery records attempts, elapsed time, published chat counts and specific failure categories. Where available it also records the numeric RPC status and Telegram’s retry delay. Record fixed event fields, safe outcome codes, timings and counts. Passwords, recovery codes, Telegram secrets, browser grants, paths, user identifiers and archive content have no fields in this log format.

The `WTelegram` component records library callbacks and decoded replies. The callback logs connection and chat-list requests and replies at DEBUG. It logs supported RPC, socket, decoding and connection failures at WARN or ERROR. Callback records use fixed event names, numeric RPC status and flood-wait duration. [WTelegramClient callback call sites](https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/Client.cs)

`LibraryReplyShape` records at DEBUG describe decoded dialog lists, history pages and non-empty live difference replies before TeleVault maps them into archive records. The `replyShape` object contains the reply kind and aggregate counts for categories such as chat types, pinned entries, new messages, edits, deletions and messages with media. Use these counts to construct test replies with independently generated identifiers and content.

The producer uses a 1,024-record queue. The desktop reports dropped records and write failures and limits the time spent flushing on exit. Capture and committed archive state have independent lifetimes.

## Framework decision and qualification

Focused tests cover structured events from consecutive launches, threshold persistence, size rotation and retention with a small file limit. Long-duration rollover and retention measurements remain post-MVP work. [Writer tests](../../dotnet/TeleVault.Windows.Tests/DiagnosticLogTests.cs) · [Release planning](../planning/staged-delivery.md#post-mvp-validation-work) · [Package notices](../../THIRD_PARTY_NOTICES.md)
