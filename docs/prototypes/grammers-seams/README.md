# Can the Windows MVP use stock Grammers?

**Recommendation awaiting owner verdict, 2026-11-18.** Use pinned Grammers 0.12.0 for the first Windows executable. Give TeleVault ownership of protected session storage, raw login responses, and a transaction that saves each whole update batch with its restart position. One product choice remains. Grammers can lose updates while capture is running without telling the archive exactly where the loss occurred. The owner must choose whether visible coverage uncertainty and reconciliation are sufficient for the MVP. [Decision ticket](https://github.com/SapkaLabs/TeleVault/issues/24)

| Question | Windows result | Implication for the MVP |
| --- | --- | --- |
| Can the same Windows user resume a protected session? | A fresh process recovered a synthetic 256-byte DC key, scoped peers and saved positions through the public Session interface and current-user DPAPI. Foreign workspace, account, registration revision and generation were rejected. | Bind scope inside the protected record and fence writes against the active owner. Persist peer information needed for catch-up. [Session results and write-path inventory](session.md) |
| When can the archive save progress? | For edits A → B → A, the first returned edit was at 11, but an immediate receiver sync already reported 13. Saving only the first edit with the prior checkpoint resumed at 10. Saving the full public batch with its checkpoint resumed at 13. Both retained distinct edits under the tested redelivery conditions. | Use the lower-level public batch receiver. Stage SDK state proposals, including discovery writes. Advance archive progress only with a durable decision for every batch item and the peers needed for recovery. [Recovery and identity evidence](updates.md) |
| Can the archive tell what a difference reply meant? | An empty account reply and a too-long account reply both returned zero updates. In a channel example, a raw too-long reply contained one snapshot message. The public normalization returned zero updates and advanced that channel from 40 to 70. | An empty batch cannot certify coverage. Recovery must admit known evidence and mark uncertain intervals. Accessible history can refill snapshots while intermediate edits and deletions may already be unavailable. [Channel fixture](src/difference.rs) · [Pinned channel normalization](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-session/src/message_box/adaptor.rs#L401-L423) |
| Can login stay in the backend? | Raw typed requests and synthetic replies preserved delivery type, retry delay and the replacement code hash. A fixed valid 2FA fixture produced a proof with fresh local entropy. The adapter classified unsupported challenges and quarantined stale success. | A narrow raw login adapter must verify identity before capture and confirm remote revocation before declaring cleanup complete. Live interoperability and proof verification are release checks. [Login evidence](auth.md) |

## The owner’s choice

**A. Use the public API and report uncertain coverage (recommended for the fast MVP).** Keep every committed revision. Present live capture status separately from history coverage. Reconcile accessible history after interruptions, on recovery/queue warnings, and periodically while running. When loss cannot be localized, show coverage as unverified, including during otherwise healthy live capture. A short-lived edit followed by a deletion can disappear before reconciliation ever sees it. Stock Grammers can drop an input on a full sender queue. Its rate-limited diagnostic cannot guarantee one durable signal per loss. [Pinned sender loop](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-mtsender/src/sender_pool.rs#L532-L569)

**B. Require explicit library loss signals before release.** Add a bounded adapter/upstream change exposing durable-consumable queue-loss and raw difference outcomes, including channel snapshot data. Feed those into the same scoped archive transaction and check compatibility on upgrades. This makes more local loss observable. Telegram can still withhold intermediate history. The cost is development and maintenance before the MVP ships. The raw difference processor was exercised with valid synthetic inputs. Completing a parallel Telegram update engine would add a much larger maintenance commitment.

**C. Reopen transport selection.** Compare TDLib if these limits or real login interoperability make Grammers unsuitable. TDLib would need its own Windows packaging, protected-storage and crash-recovery evidence. [Earlier transport decision](https://github.com/SapkaLabs/TeleVault/issues/9)

The committed MVP data guarantee remains the full observed text/media history, with explicit deletion records. A source position belongs to a particular stream. The fixture found two distinct difference messages with the same endpoint. A peerless deletion with multiple possible owners stays unresolved. An incomparable historical snapshot cannot replace confirmed current content. [Archive contract](../../specs/windows-mvp-archive.md)

## Reproduce and inspect

Run the following in PowerShell from the repository root on the prepared Windows host. The verifier uses the pinned toolchain and populated dependency cache, creates synthetic temporary fixtures, and runs all four probes including fresh-process recovery.

```powershell
.\docs\prototypes\grammers-seams\verify.cmd
```

For a fresh cache, follow the [isolated tooling setup](../grammers-prerequisites/README.md), then run the following in this prototype directory with those task-local Cargo/Rustup homes. The Windows verifier uses frozen mode and checks the build and executable exit statuses. [Manifest](Cargo.toml) · [Lock](Cargo.lock) · [Verifier](verify.cmd)

```text
cargo +1.100.0-x86_64-pc-windows-msvc fetch --locked --target x86_64-pc-windows-msvc
```

Use the [interactive restart walkthrough](recovery.html) to step through the first-edit and whole-batch cases. The [Windows run output](observations.txt) records the executable's results. Windows 11 Pro build 26300, Rust/Cargo 1.100.0, MSVC toolset 14.51.36231, SDK 10.0.26100.0 and Grammers revision `e61cf8585e1e9969ab81eda9fb4725a1500e2d86` were used. The lock contains 161 entries, including the harness and packages for other targets. Windows-filtered Cargo metadata identified 115 dependencies. The updated inventory records their features, sources and 223 license/notice file hashes. [Dependency provenance](dependency-provenance.json)

## Implementation acceptance

- Before acknowledging a batch, exercise the selected SQLite implementation with owner generation changes, peer acquisition or failure, storage pressure, interruption during commit and duplicate restart delivery. The current probe reopens flushed synthetic files after process exit. The prior SQLite probe supplies separate crash evidence. [Earlier intake experiment](https://github.com/SapkaLabs/TeleVault/blob/63167f1410f967d60644e7ceb72639be34ccf568/docs/prototypes/telegram-intake/README.md)
- On a separately authorized test account, verify code/2FA, identity, resend restrictions, cancellation races, DC migration and confirmed revocation. Exercise offline catch-up, queue pressure, known and unknown coverage, concurrent accounts, media reference renewal and interrupted download of the exact revision.
- Walk browser login → discover by name → select → capture → view live → change policy → restart on Windows. Verify account isolation, retained edits/media/deletions, meaningful coverage and the accepted browser release checks. This evidence informs R01/R06/R07/R17/R19/R20 and A01/A02/A05/A13. [Windows Telegram contract](../../specs/windows-mvp-telegram.md) · [Browser access contract](../../specs/local-access.md)

All Telegram inputs were synthetic. The probe used real Windows DPAPI, Grammers session/update interfaces and generated TL codecs. Server outcomes, remote revocation, live backfill and production storage behavior remain acceptance work.
