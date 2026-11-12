# Telegram-Archive: feature and logic extraction

Inspected on 2026-11-10. Source release: **v9.7.0**, exact commit **f12a676785f0b8dae75feab53ac1d4217cc27bfe**. This is the release relevant to the earlier installation. The broader [alternatives report](alternatives.md) also inspected a later default-branch commit; findings there are separately pinned.

Decision update (2026-11-12): [original TeleVault code uses MIT and independent implementation](https://github.com/SapkaLabs/TeleVault/issues/6). This inventory is behavioral research, not authorization to copy, adapt or translate upstream source or tests into the application. The attributed GPL snapshot remains unchanged.

## What was actually taken

Seven unmodified source/test/license files (191,905 bytes total) are included under [third_party/telegram-archive](../../third_party/telegram-archive/README.md), with a cryptographic provenance manifest. No Python runtime, database, credentials, chat content, or deployment configuration was imported. No Rust translation has been claimed.

The snapshot is a source-reading reference. New Rust acceptance scenarios must be independently authored from the agreed TeleVault behavior; upstream test code is not reused. Its presence does not make the new application a working fork.

## Features to retain or improve

| Upstream behavior and source | TeleVault treatment | Baseline link |
|---|---|---|
| Scheduled/incremental history capture plus live listeners: [backup](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/telegram_archive/telegram_backup.py), [listener docs](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/docs/configuration/listener.md) | Keep distinct backfill/live/reconciliation responsibilities; add durable ownership and event recovery across distributed workers. | R10, R17 |
| Account-specific chat filters and scoped records: [configuration](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/telegram_archive/config.py), [identity regression tests](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/tests/test_media_row_identity.py) | Preserve account context and add independent workspace ownership; a shared viewer grant is not a full tenant. | R05, R06, R18 |
| Recorded edits, deletions and media revisions: [message snapshots tests](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/tests/test_message_snapshots.py), [media versions tests](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/tests/test_media_versions.py) | Propose explicit revision provenance and user-decided retention. Only observed historical changes can be preserved. | R20 |
| Chat type, ID, topic and folder rules: [chat configuration docs](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/docs/configuration/choosing-chats.md) | Use a browser selector with names and rule previews; numeric IDs remain internal. Add defined sender-level rules. | R08, R16 |
| Type/MIME/size media filtering and recoverable skip reasons: [media docs](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/docs/configuration/media.md) | Keep media metadata even when download is deferred, and distinguish policy exclusion from failure. User-requested all-media capture must be possible. | R09, R15, R20 |
| Content hashes, sharded local files and integrity checks: [message helpers](../../third_party/telegram-archive/telegram_archive/message_utils.py), [integrity implementation](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/telegram_archive/media_integrity.py) | Carry over verified publication and repair concepts; replace filesystem/symlink assumptions with explicit blob references and tenant-scoped authorization. | R04, R17 |
| Normalized transcripts, callbacks, retry identity: [retained contract](../../third_party/telegram-archive/telegram_archive/transcription_contract.py), [provider docs](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/docs/configuration/transcription.md) | Generalize to typed connector results, workspace/provider/job identity, replay protection, egress permissions, and cost controls. | R12, R18, R19 |
| Existing viewer updates, search and export: [project overview](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/README.md) | Retain usable archive navigation and export ideas; add replayable browser events and browser-driven capture administration. | R07, R10, R14, R21 |

## Concrete behavior relevant to independent implementation

1. **Temporary downloads are not completed objects.** `finalize_atomic_download` handles paths returned by Telethon, intended final names, and missing temporary files. `check_complete_download` compares known declared size. TeleVault needs the same invariant across local rename and remote multipart publication, with metadata committed only after verification. The [retained tests](../../third_party/telegram-archive/tests/test_atomic_download_helpers.py) cover temporary suffix leakage and path traversal.

2. **Filename and object identity are different.** `sanitize_media_filename` strips unsafe path components, while hashes help identify bytes. TeleVault should use generated storage keys, preserve original names as metadata, and authorize reads through tenant-owned references. A content hash is not a capability or a globally authorized file path.

3. **Retry only refreshable failures.** `is_media_location_error` matches known Telegram RPC types/codes precisely. Re-fetch the originating message to refresh a stale media reference, retry with bounded backoff, and isolate failure to that item. Adapt the logic to the chosen Rust client's actual errors; do not assume Telethon exception types exist there.

4. **Folder admission is not the same as a displayed folder.** `resolve_include_folder_chat_ids` unions explicit peers for selected folders. `resolve_folder_member_ids` additionally considers known chat categories and some state. Explicit include/pinned entries take precedence in that implementation. Dynamic folder flags depend on available metadata. This is an optional selector reference, not a requirement to make the user organize Telegram folders.

5. **Processing identity includes options.** `options_tag` canonicalizes options; `attempt_key` includes media content identity, options and the logical attempt. TeleVault must also scope identity to workspace/provider and distinguish retrying the same request from deliberately starting a new attempt. Using only a global content hash would risk cross-tenant result sharing.

6. **Callbacks must bind the original request.** `verify_webhook` checks timestamp, raw-body signature and constant-time comparison; `apply_job_outcome` centralizes terminal processing outcomes. Signature verification alone does not prevent replay: persist callback identity and match the stored provider job, workspace, source and policy revision before accepting state changes.

7. **Missing storage is not evidence of deleted content.** The upstream integrity module distinguishes inaccessible roots from missing individual files. TeleVault should check backend health and object-reference state before marking blobs absent or scheduling garbage collection. Use declared sizes and checksums; upstream format-specific truncation heuristics are useful repair evidence, not universal proof of integrity.

## Behavior to change rather than reproduce

- Browser administration should be complete for account authorization, discovery, and policy edits. Viewer login is a separate flow from Telegram login.
- Environment-configured account/capture settings become versioned server-side configuration. Retain environment variables only for bootstrap concerns.
- Upstream media documentation says `DOWNLOAD_MEDIA=false` can omit media rows permanently for already-ingested messages. Preserve allowed media discovery metadata so changing a policy can re-evaluate it later.
- Local shared chat directories and global deduplication assumptions do not define tenant isolation. Treat content references, jobs and grants explicitly.
- Upstream audio extraction/transcription is useful prior art; general compact-video rendition and retention policies need their own state model.
- A historical viewer incident in the original deployment came from opening an authenticated WebSocket before login. The replacement's event subscription lifecycle must follow application authentication and revocation. This is user-session evidence, not a claim that all upstream versions still contain that bug.

## Licensing and validation limits

The upstream README declares GPL-3.0-or-later. Original license text and exact source are retained. The selected TeleVault approach is MIT for original material and independent implementation, without copying/adapting/translating these source or test files into the application. The snapshot retains its GPL license and is not part of the runtime package; other dependencies keep their own terms and notices.

This preparation inspected code and docs but did not execute the upstream suite, connect Telegram accounts, benchmark the application, or validate every implementation detail. Snapshot hashes are checked independently. New tests must exercise TeleVault's public behavior, not blindly mirror these Python functions.
