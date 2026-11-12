# Telegram intake: throwaway decision experiment

Date: 2026-11-12. Status: **prototype evidence awaiting human review; transport and adapter are not selected**.

Question: what must TeleVault save before advancing a recoverable intake position, and how should it represent a crash window whose missed edits/deletions cannot be reconstructed? This is the bounded asset for [Prototype Telegram intake checkpoints and crash-gap reporting](https://github.com/SapkaLabs/TeleVault/issues/18), on the [decision map](https://github.com/SapkaLabs/TeleVault/issues/1).

## Run and inspect

Double-click [intake-prototype.html](intake-prototype.html). It is one self-contained HTML file with no server, install, network access or persistence. Its pure reducer and thin page shell are separate script blocks. Free-play controls remain available; selecting a guided case resets every synthetic workspace/account. Guided steps explain the receipt/commit distinction, unsafe bulk state, durable recovery, retained text/media revisions, pressure/order, discovery and ownership boundaries. Switching the account selector shows independent state.

For actual SQLite process-exit observations, run from the repository root:

```powershell
python docs/prototypes/telegram-intake/sqlite-crash-probe.py
```

Python 3 is required only for this separate experiment, not the HTML or proposed MVP. Every run creates new `PROTOTYPE-WIPEME-televault-intake-*` databases in the OS temporary directory. It does not open an existing archive, remove scratch data, connect to Telegram, or touch the external Telegram-Archive installation. The output includes only the scratch directory's basename, synthetic input and relevant runtime versions. [Recorded SQLite observations](sqlite-observations.json) and [guided-model observations](model-observations.json) are reproducible evidence snapshots, not TeleVault application tests.

## What actually ran

| Evidence layer | Exercised | Limit |
|---|---|---|
| Interactive model | All seven guided action sequences replayed in Node; initial desktop/mobile rendering checked with no console errors | Invented, stable transition IDs and a contiguous scalar source counter; not Telegram state, a real deduplication algorithm, actual media bytes or a client |
| SQLite process exits | Seven fresh scratch DB cases, child `os._exit(71)` with no connection finalizers, reopen and project saved intake | Abrupt process exit, not power loss, killed storage driver, hardware durability or a Rust SQLite package |
| SQL ownership/scope boundary | Old generation rejected; unknown workspace rejected; valid current owner accepted; same numeric transition in three independent scope keys | Trusted caller supplies the scope. This does not test browser authentication or prove tenant isolation across an application |
| Pinned Grammers boundary | Selected upstream source inspected and hashed; see below | **No Grammers code compiled or executed** |
| Pinned TDLib boundary | Prior report plus pinned JSON public interface inspected | **No TDLib runtime or actual callback executed**; a synthetic unsaved callback cannot establish a replay guarantee |

Observed host: Windows 11, OS version `10.0.26300`, AMD64; Python `3.12.10`, SQLite `3.49.1`, Node `24.12.0`. Read-back settings were WAL, `synchronous=2` (FULL), foreign keys enabled and 2000 ms busy timeout. These versions/settings describe the experiment, not supported release platforms, a selected dependency or performance claims. Neither Cargo nor Rustc was available on PATH, and the usual current-profile Rustc path was absent; no SDK was installed. No account connection was attempted. Repository validation passed 72 documentation targets/anchors and all seven reference hashes/byte sizes; whitespace checks passed.

## Recorded results

All seven SQLite children exited at the intended point with code 71. All reopened databases reported `integrity_check: ok` and no foreign-key violations.

| Exit point | Durable intake on reopen | Observations before recovery | Observations after projection recovery |
|---|---:|---:|---:|
| Callback stand-in received; no journal write | 0 | 0 | 0 |
| Journal/checkpoint writes inside uncommitted transaction | 0 | 0 | 0 |
| First item committed; remaining two uncommitted | 1 | 0 | 1 |
| All three intake items committed; no projection | 3 | 0 | 3 |
| Projection transaction uncommitted | 3 | 0 | 3 |
| Projection committed | 3 | 3 | 3 |
| Deliberately unsafe client-position advance to 3 after only item 1 | 1 | 0 | 1 |

In the unsafe case the saved archive prefix was 1 while the synthetic saved client position was 3. A latest-state scan cannot supply the missing `abc123` edit, its earlier media bytes or an unknown source-deletion time. The model's replay button deliberately assumes a replayable source after the saved client position; it is not evidence either client will replay that way.

The separate SQL ownership run recorded `old_owner_accepted=false`, `unknown_workspace_accepted=false`, `current_owner_accepted=true`. Duplicate delivery with the same synthetic identity did not add intake/history. Workshop/Pine retained three transitions; Workshop/Cedar and Studio/Pine each independently retained their own transition 1. This checks composite keys and transaction fencing in the small probe, not the whole future authorization system.

The history walkthrough retained four live transitions (`abc`/photo A → `abc123`/photo B → deleted → `abc`/photo A), plus a separately identified older backfill snapshot. A duplicate of the edit added no observation; the genuinely later return did. The older snapshot remained evidence without replacing the newer live projection. Deletion source time stayed unknown while observation time remained recorded. Referenced photo A/B were retained as synthetic identifiers; no download, hash verification or file publication was exercised. The separate [policy contract](../../specs/windows-mvp-policy.md) and [storage contract](../../specs/windows-mvp-storage.md) still govern real retained media.

## Source boundary and missing client proof

The prior [immutable Telegram capability report](https://github.com/SapkaLabs/TeleVault/blob/d21bcbd286d83e7cdf5f45b4ac5ec0ad7d431dfb/docs/research/wayfinder-telegram-capabilities.md) pins Grammers 0.12.0 at `e61cf8585e1e9969ab81eda9fb4725a1500e2d86` and TDLib 1.8.70 at `c8828d50f5eac2fc7089ce1089d7ce9095c61b5e`. This prototype does not update their versions or claim they remain newest.

Source fetched from immutable Grammers raw URLs on 2026-11-12:

| File / relevant lines | SHA-256 of fetched bytes | Observed seam |
|---|---|---|
| [Client update stream](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-client/src/client/updates.rs), 24–55 | `e2aabb988b6fbef04f1a809ba97e1e0bef9fd5d251dc555af3343dffb0c9ec26` | A batch is buffered, individual items returned, and sync delegates to the receiver; returning one item is not a commit acknowledgement |
| [Update receiver](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-mtsender/src/updates_receiver.rs), 235–245 | `50d76ea182ab87b532c2caed1384e69f69b026a2e33a635217cf0e4358a6cffd` | Sync writes the current message-box session state, not an application-supplied archive acknowledgement |
| [Dialog discovery](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-client/src/client/dialogs.rs), 96–103 | `2915d0db98551102bd6f5820669ec5365c14a5112c8a6383204c7a2c84c9fc48` | Discovery writes returned channel state into the session; separating discovery from archive acknowledgement needs an adapter, not merely separate UI counters |

These are source observations, not a demonstrated failing runtime. Source was inspected in temporary files; no upstream implementation was incorporated into this independently written prototype. Existing attributed GPL reference files remain unchanged.

The pinned [TDLib JSON interface](https://github.com/tdlib/td/blob/c8828d50f5eac2fc7089ce1089d7ce9095c61b5e/td/telegram/td_json_client.h) describes receiving responses/updates and applying them in order. It does not expose a transaction with TeleVault's SQLite commit. The prior report found no documented external archive acknowledgement/rewind guarantee; this is an absence-of-guarantee finding, not proof TDLib always loses a particular callback.

## Recommendation for human review

Use durable intake before advancing any **TeleVault-controlled** recoverable position, then replay committed intake into archive observations/current view after interruption. The authoritative intake and its checkpoint share one SQLite transaction and the scoped owner-generation fence. A separate journal table is one candidate; committing archive observations and checkpoint directly in the same transaction is another. The evidence supports the atomic boundary, not a mandatory extra subsystem or permanent retention of every operational envelope. Durable browser events/job records remain a later decision.

Do not substitute receiver/batch state, dialog-discovery state, maximum message ID or browser cursor for a durable archive position. Protocol stream positions can advance over updates intentionally outside capture policy only after their scoped policy outcome is safely recorded; policy filtering is not a reason to acknowledge unsaved selected-chat content. Real ordering uses MTProto's multiple message boxes or a documented client contract, not this scalar counter. Duplicate identity must distinguish a retry from a real later A → B → A transition; no content-hash-only deduplication is proposed.

On known loss, too-long gaps or an unverified restart window, show explicit coverage uncertainty and reconcile currently accessible history. Reconciliation may add evidence but cannot clear a historical revision gap just because the latest view matches. If the SDK cannot report every drop, the product must not imply all gaps are detectable. The model unconditionally adds a restart warning to make that limit visible; its text is not proposed final product copy or an exact persisted coverage-range schema.

Alternatives and implications:

- **Direct atomic archive commit:** fewer intake states; requires capture persistence to keep pace before acknowledging input. Needs a client boundary that can hold/replay uncommitted deliveries. Still cannot recover a callback lost before the commit if the SDK already consumed it.
- **Durable intake then projection:** shorter intake work and reconstructible projection; requires scoped identities, journal lifecycle/recovery and bounded storage. It shrinks the receipt-to-save window without eliminating it and does not make client-managed state transactional.
- **Client state plus latest-history reconciliation alone:** simpler integration, but insufficient to reconstruct missed intermediate edits/deletions. Reject as a claim of complete captured revision history; a transparent best-effort recovery policy would need explicit human acceptance and does not weaken already saved history.

Security/operations: every key and cursor belongs to its workspace/account/stream, and stale owners must fail the same transaction that would write content/checkpoints. Intake can contain private text and media references; it belongs in the private archive boundary with the same logging, permissions and recovery controls, not in operational logs. Disk-full or failed intake commit must not advance TeleVault's acknowledgement. Client authorization remains subject to the [Windows threat model](../../specs/windows-mvp-threat-model.md); an ordinary plaintext SDK session database is not approved by this experiment. Journal GC, media-byte recovery, policy revisions and client-secret protection are not implemented here.

## Evidence still required before selecting the transport

Human review can accept or change the recovery behavior above, but cannot turn the synthetic adapter into client proof. Keep the prototype ticket open until its scope/evidence verdict is explicit. Proposed minimum next experiment on a Rust-capable Windows host, without a real account:

1. Exercise the pinned Grammers **public** stream/session seam with a multi-item batch and a recording session implementation. Crash after the first versus last durably committed item, restore common/channel state and peer data, and repeat dialog discovery. Establish whether public APIs can enforce the intended checkpoint boundary; if private internals or a maintained patch are required, record that as a transport trade-off rather than silently modeling them.
2. For TDLib, demonstrate only what the public runtime can exercise offline. Distinguish callback injection into a wrapper from a real TDLib callback/DB restart. Until replay/ack evidence exists, retain the delivered-but-unjournaled loss limitation and decide whether that limitation meets the MVP contract. Do not require a large TDLib integration merely to discover it exposes no external acknowledgement.
3. Do not block the MVP on distributed or capacity proof. Bound required checks to two independent local account scopes, generation fencing, queue pressure, too-long/undetectable loss disclosure, duplicate/reordered observations, and immediate live capture interleaved with older backfill. Media refresh/resumption and login cancellation remain specific acceptance questions for transport/session design; this probe does not claim them answered.

Relevant authority: R01/R06/R08/R17/R20 and A05/A11/A13 in the [baseline](../../specs/baseline.md), [glossary](../../../GLOSSARY.md), [candidate architecture](../../specs/architecture.md), and the accepted [captured-history policy decision](https://github.com/SapkaLabs/TeleVault/issues/10). Numerical positions, transition IDs, two-slot pressure and timestamps are synthetic experiment inputs, not user requirements, scale promises or production schemas. No production implementation, account login, deployment, PR or merge is part of this artifact.
