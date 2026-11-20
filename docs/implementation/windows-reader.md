# Windows archive reader

The reader starts with an account-scoped chat list. The conversation uses the archived chat and source message ID together for pagination and links. Verified chat migrations keep both source identities available. The reader follows new arrivals at the newest position, and keeps the visible message and offset when the owner is reading older messages. Chat details, retained media and captured history open beside the conversation on wider screens and take its place in narrow windows.

Search defaults to the active account and can be narrowed to one chat. Chat names and message results have separate counts and cursors. The SQLite migration creates and populates FTS5 indexes for existing archives. Index updates share the capture transaction. Current search includes the latest confirmed text before a source deletion and points to the retained observation. Superseded and unresolved observations are available through history. Search uses a request body, renders excerpts as plain text, and stays in tab memory.

Discovery saves a group of pending chat changes in a single desired policy revision. A stale write leaves the draft available for deliberate reapplication against the newest revision. Desired and applied revisions are visible. The Capture status view shows the selected account's work and distinguishes connection loss, job waits and actions that require attention. Settings show the active archive folder and storage status and link the owner to the offline relocation procedure. Choosing a theme or a chat saves an owner-scoped preference. Saved references are verified on reopen.

## W2 synthetic evidence

The Windows checks use disposable profiles, synthetic Telegram observations and the browser's real local authorization path. The local host was Windows 11 Pro x64 build 26300 with Edge 157.0.4341.60. The reader test used a 1440 px window, then a 360 px viewport with 150% visual zoom and keyboard navigation.

| Scenario | What the tests exercise |
| --- | --- |
| 1. First capture | Browser registration and login, same-name discovery before capture, explicit selection, desired/applied acknowledgement, live and historical messages, and original media for a selected chat. The protected account fixture verifies that other chats start unselected. |
| 2. Account isolation | The same peer and message IDs appear in Pine and Cedar. The browser holds a roster request from the outgoing account while switching. Scoped searches check exact counts and snippets across colliding workspace/account data. Pausing Pine leaves Cedar receiving updates, and Pine's archive remains readable after disconnect. |
| 3. Captured history | The reader shows `abc → abc123 → abc` in observation order, a collapsed deletion marker, an unavailable earlier attachment and a verified later original. The search hit retains its deletion label and opens the matched observation. The capture tests exercise ambiguous and historical candidates independently. |
| 4. Reading context | With history open, earlier and newer commits preserve the visible message offset. Closing history restores keyboard focus. The browser pages earlier, goes to newest, seeks to the exact search result, and returns to the focused result with the query still present. The search request carries no text in its URL. |
| 5. Live selection | Competing tabs submit stale and current drafts. The stale write preserves the draft until deliberate reapply. Deselection while a media job is in progress preserves its committed progress. Reselection finishes the original in the same account session. |
| 6. Wait and retry | Work tests cover controlled storage pressure, a missing media root, known waits and the persisted five-failure budget. The replay fixture opens Capture status and uses manual Retry, then sees the interrupted job's retry state after restart. |
| 7. Lock and reopen | Browser refresh and lock reject old grants. A fresh launch continues the previous login attempt and restores authorized capture state. The replay fixture restarts the backend and rotates the stream epoch while preserving the open conversation. |
| 8. Keyboard and narrow reader | The Edge fixtures exercise keyboard activation and restored focus in the timeline and search return path, the narrow/zoomed navigation, theme selection, and cancel/accept on the disconnect confirmation. Empty, loading, stale draft and unsupported-login behavior are exercised with synthetic data. |

```powershell
npm ci --prefix web
npm run --prefix web build
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
npm run --prefix web test:browser
cargo build --locked --release
```

## W3 walkthrough evidence

Use the [packaged reader recipe](windows-package.md#packaged-reader-walkthrough) with a fresh Edge profile and repeat the Windows browser suite from the same candidate. The report from the package and the browser suite give different observations about the same reader.

| Walkthrough boundary | Evidence |
| --- | --- |
| 1. Open and connect | The clean guest verifies the ZIP, starts the executable through Windows, and opens the default Edge profile. The browser fixture exercises registration, login, reopen, cancel, unsupported challenges, pause, and revocation without using Telegram accounts outside the fixture. |
| 2. Discover and select | The browser fixture discovers same-name peers for two synthetic accounts. It applies selected drafts, checks a stale edit and watches an interrupted media job resume after reselection. |
| 3. Capture and browse | The packaged reader switches between two accounts with the same chat name and verifies scoped search, deletion, retained history and restored focus. The browser fixture adds independently captured live/backfill text, revision-specific media, history during incoming changes, and keyboard, narrow-window and zoom checks. |
| 4. Follow commits and restart | The package runner locks the old tab, stops the backend and measures the interval until the new process restores the retained chat. The browser tests measure visible commit and persisted restart recovery, compare a rollback with its last durable checkpoint, and exercise replay, pruning and resnapshot. |
| 5. Interrupt storage | The media and scheduler fixtures cover retained originals and job state around interruption. The Windows volume, verified copy, recovery and upgrade checks are tracked with storage qualification. [Storage and recovery](https://github.com/SapkaLabs/TeleVault/issues/39) |
| 6. Exercise access | The package runner checks the default browser lock and handoff. The browser fixture runs scope and cursor checks, and the access qualification records the native identity, actual TCP and worker lifecycle gates. [Access qualification](https://github.com/SapkaLabs/TeleVault/issues/37) |

Use the eight scenarios above as the synthetic reader matrix. The browser run checks explicit loading and search error states by holding a roster response and aborting one search, then verifies that search can recover. The backfill sample records one completed job with a committed progress count for each account. Sample timings describe the tested workload. Live Telegram requires separately authorized evidence. [Packaged walkthrough](https://github.com/SapkaLabs/TeleVault/issues/38) · [Telegram interoperability](https://github.com/SapkaLabs/TeleVault/issues/40)
