# Windows capture and history

Selected chats use the account's authenticated Grammers connection. Live intake and the durable history worker run independently. Each history request reads at most 64 messages, with a saved upper bound and an exclusive pagination cursor. Reconciliation runs after capture starts, after reported interruptions, and periodically while capture is active. Source errors leave archived observations visible.

TeleVault consumes complete Grammers receiver batches. The session adapter stages the proposed position in memory. One SQLite transaction checks the process owner, authorization generation, policy revision and source controls. It writes the batch outcomes, the eligible position, DPAPI-protected peer capabilities, and any required jobs. Failed admission discards the receiver and starts again from the saved position. Pausing and resuming increments a separate control revision. An attempt from before the pause cannot publish after resume.

Telegram account, secondary and channel positions are evaluated independently. A quiet advance without corresponding evidence can signal a missing interval. The affected durable position stays at the earlier point while independently evidenced streams can advance. Recovery of accessible history does not certify the contents of that interval. The browser shows connection status and capture coverage separately.

Message observations keep their owning workspace, account, chat and message identity. Proven replays point to the original observation. A later confirmed return to earlier text retains its own revision. Difference endpoints and unsequenced snapshots do not order conflicting same-message states. A known-channel deletion can show a deletion marker while retained history remains available. An account-wide deletion without a proven chat is saved as protected unresolved evidence. Directory names, missing source fields and encrypted media references retain their own provenance.

A verified migration requires the predecessor's Telegram migration reference, the matching successor metadata, and a successful history access probe on the same connected account. The original histories keep their own identities. The owner sees where they join and explicit deselection takes precedence over inherited selection.

Typed Telegram photo and document descriptors are protected with current-user DPAPI and bound to the account, peer, message and attachment identity. Captured media metadata and original-acquisition jobs commit with the observation. Original byte acquisition and publication are tracked separately. See the [media ticket](https://github.com/SapkaLabs/TeleVault/issues/34).

## Verification

Run on Windows with the pinned Rust toolchain, Node and Microsoft Edge.

```powershell
npm ci --prefix web
npm run --prefix web build
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
npm run --prefix web test:browser
cargo build --locked --release
```

The Rust cases exercise transaction rollback, reuse of a committed receipt, independent account ownership, ambiguous deletions, a stale owner after pause and resume, history cursor recovery, protected evidence, independent Grammers positions, and migration with an explicitly deselected successor. The Edge fixture uses the normal Windows backend and synthetic Telegram responses. It verifies selected chat intake, history, deletion markers, coverage wording, account isolation and recovery after process termination.

Live Telegram qualification uses separately authorized test accounts and is tracked in the [Windows interoperability gate](https://github.com/SapkaLabs/TeleVault/issues/40).
