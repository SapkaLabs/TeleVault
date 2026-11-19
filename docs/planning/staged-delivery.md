# TeleVault staged delivery and release gates

Start with one runnable Windows path. A launch opens the browser, an explicitly selected chat produces a committed message, and reopening the archive shows that message again. Build the rest of the personal archive around that path. **The first user release is the Windows MVP at the end of W3.** W1 and W2 are internal checkpoints.

The owner chose a Windows-tested executable folder, a local owner and workspace, multiple Telegram accounts, named pre-capture selection, all media and full captured history. The ordering and evidence checklist below are technical decisions made under delegated judgment. The [scope decision](https://github.com/SapkaLabs/TeleVault/issues/2), [baseline](../specs/baseline.md) and [module interfaces](../specs/module-interfaces.md) define the handoff.

## Windows build order

| Stage | Build through the normal entry point | Pass when |
| --- | --- | --- |
| W1 · Launch to first durable text | Start the Rust executable, authorize the browser, open a private archive with one writer, and use a synthetic account adapter for discovery and intake. Select a named chat in an empty archive. Commit a complete batch, its eligible checkpoint and event, and read the conversation through the scoped browser API. | The row appears without refresh and survives a restart. Rolling back that batch leaves the prior checkpoint and emits no visible row or event. An unselected chat stays absent. A second launch reaches the existing backend. The fixture runs in the test harness only. |
| W2 · Build the usable archive | Connect the selected Grammers adapter, owner-supplied Telegram app registration and browser code/2FA flow. Exercise two independent accounts, live intake plus accessible-history backfill, full captured revisions, managed original files, current search, chat-list/conversation/history views and live policy changes. | Run the walkthrough below through both accounts. Capture continues with the tab closed. Reopen the executable and read the intervening history. A stale policy write or cancelled login cannot reactivate capture. Earlier text and media remain available after an observed edit or deletion. |
| W3 · Qualify the executable folder | Run the integrated release candidate on a documented Windows machine and actual default browser. Test recovery, security, accessibility, package replacement and moving the archive. Bundle required runtimes and assets. | Every Windows check below has a recorded outcome on the candidate. Give the owner the supported configuration, operating instructions, limits and recovery procedure. A failed required check holds the release and identifies the responsible contract. |

Starting with a single-account viewer would postpone the collision and ownership cases to a data migration. Starting with Docker or a generalized job broker would put deployment work ahead of the requested local reader. A synthetic first slice makes the commit and restart behavior repeatable while actual Telegram interoperability remains a release gate.

## Windows acceptance walkthrough

Use independent synthetic accounts A and B with overlapping peer/message identifiers and two accessible chats with the same display name. Seed a foreign workspace through a test fixture. Keep the shipping UI single-owner. Record the result at each boundary so a successful final screenshot cannot hide an earlier loss.

1. **Open and connect.** Launch the package on a clean user profile. Configure app registration in the browser. Complete supported login challenges, reopen the executable during login, cancel and retry, and exercise unsupported challenges and failed logout. Show that B keeps working when A is paused, disconnected or requires fresh authorization. Exercise the real Telegram login, discovery, media and revocation paths in a separately authorized test-account run. Retain sanitized outcomes only. [Telegram contract](../specs/windows-mvp-telegram.md)
2. **Discover and select.** With no archive rows, distinguish both named chats by account and peer. Select one, save the expected policy revision, observe its applied revision, and start live capture alongside accessible backfill. Deselect during a transfer and then reselect. Reject stale edits from a second tab. Old work cannot attach a result after losing authority. The selection, retained originals and Telegram authorization survive the change. [Policy contract](../specs/windows-mvp-policy.md)
3. **Capture and browse.** Follow one scoped message through `abc → abc123 → abc → deletion observed`, including duplicate delivery, media replacement and an unavailable older file. Show each distinct captured transition and each retained original, label unknown source times, and keep ambiguous deletions separate. Older backfill cannot overwrite newer evidence. Account switching, search counts, snippets, byte ranges and history preserve scope. Exercise all eight reader scenarios, including focus during backfill, narrow window, keyboard and zoom. [Archive identity](../specs/windows-mvp-archive.md) · [Reader scenarios](../specs/windows-mvp-ui.md)
4. **Follow commits and restart.** Disconnect the browser at commit, resume after the snapshot high-water mark or explicitly resnapshot, and exercise a slow reader and a pruned, foreign or stale cursor. Trim the event log and verify that captured history remains. Stop before and after the whole-batch transaction. Restore only its last committed checkpoint and required peer state. Exercise gaps, stale generations, duplicate inputs and failed/retried work. Reconcile periodically and after interruption. Show live connection status separately from uncertainty about missed Telegram edits or deletions. [Jobs and events](../specs/windows-mvp-jobs-events.md) · [Coverage decision](../adr/0001-windows-archive-coverage.md)
5. **Interrupt storage.** Stop during download, after immutable publication and before metadata commit. Verify the original or leave work visibly pending, unavailable or tracked for reconciliation. A renewed file reference must identify the same revision. Fill and disconnect a disposable volume. Confirm affected work pauses, unrelated eligible work proceeds where possible, and the backend neither resets the root nor prunes originals. Copy a stopped archive to a larger supported drive, interrupt and resume the copy, verify database identity and referenced file checksums, then cut over. Retain the source until verification. [Storage and relocation](../specs/windows-mvp-storage.md)
6. **Exercise access across the whole path.** Use the production Rust handoff, private archive directory and current-user DPAPI session storage. Execute all six linked browser gates, including default-browser restoration, occupied port and dual-loopback failure, second user/elevation/remote pipe, bounded network writes, persistent replay and authorized range reads. Revoke access during a queued command, active event stream and slow media read. Exercise foreign scope on reads, commands, jobs, files, search and cursors. Refresh, tab closure or the absolute 12-hour limit requires reopening the executable. Backend capture and Telegram login state continue. Verify fresh-profile archive recovery requires new Telegram authorization before source work resumes. [Browser release gates](../specs/local-access.md#browser-protocol-release-gates) · [Windows threat model](../specs/windows-mvp-threat-model.md)

### Evidence required for shipment

- Record the artifact digest, source revision, resolved dependencies/features and redistributed licenses. Original work uses MIT and an independent implementation. Include the exact Windows build, CPU, filesystem, browser version/profile, fixtures, steps, outcomes and observed limitations. Launch on a clean host without developer tools, Node or a separate database installation. Read back SQLite WAL, synchronous FULL, foreign keys and packaged FTS5. Exercise schema migration, failure and safe recovery on a disposable copy. [Licensing decision](https://github.com/SapkaLabs/TeleVault/issues/6) · [Runtime and transaction ownership](../specs/module-interfaces.md)
- Measure commit-to-display time, backlog progress across both accounts, bounded queue/buffer behavior and restart recovery during the walkthrough. Publish the observed conditions and values. The Windows decision accepts functional evidence on the configuration tested. Broader compatibility and numerical service targets have their own decision.
- Supply a short owner runbook. Walk a tester through first launch, relaunch, pause versus disconnect, finding a coverage warning, storage pressure, verified drive replacement, and restoring with fresh authorization. Exercise replacing/removing the executable folder with archive data retained. Document recovery from an incompatible migration using a verified pre-upgrade copy. Explain the confidentiality of copied local archive files and how to recognize failed or pending Telegram revocation. Exclude Telegram session secrets from archive recovery copies.
- Retain a pass/fail record per gate and distinguish synthetic crash evidence from authorized live interoperability. Prior Windows probes exercised selected mechanisms. The integrated executable, real browser matrix, archive migration and live Telegram checks still require execution. If an implementation cannot satisfy a selected security or history contract, reopen the owning decision before shipping. [Browser prototype](https://github.com/SapkaLabs/TeleVault/issues/20) · [Grammers prototype](https://github.com/SapkaLabs/TeleVault/issues/24)

## After the Windows MVP

These milestones describe capabilities and their release gates. Independent design tickets can proceed in parallel. An implementation offering a combination of capabilities inherits the gates of each. Each new interface must repeat the foreign-workspace and revocation checks before it can expose archive data.

| Milestone | Decisions that must precede shipment | Evidence to add |
| --- | --- | --- |
| Rules and local processing | [Advanced rules and retention](https://github.com/SapkaLabs/TeleVault/issues/23) and [transcode profiles and processor contracts](https://github.com/SapkaLabs/TeleVault/issues/14) | Preview conflicting/unknown sender and media matches, apply new revisions live, explicitly request re-evaluation and keep all-media selectable. Convert a synthetic file, verify playability and actual size, cancel/retry, retain the original on failure and show provenance. Any retirement follows the explicit retention decision. |
| Portable ownership | [Portable export, verification and restore](https://github.com/SapkaLabs/TeleVault/issues/15), plus the key contract of each supported deployment | Export a consistent archive, import into a disposable destination, verify revisions, originals, scoped ownership and permitted metadata, detect a missing or altered object, and recover from interruption. Exercise an independent backup and restore with separately protected keys where required. Record measured loss window and restore time. |
| Multi-user access and MCP | [Application-user and MCP grants](https://github.com/SapkaLabs/TeleVault/issues/19) | Two workspaces with overlapping identifiers use the browser, HTTP and selected MCP transports. Revoke membership or a client grant during access. Deny subsequent protected reads and mutations, including snippets, cursors, jobs and media. Preserve account independence and audit the administrative action. |
| Docker/server and remote storage | [Later support envelope](https://github.com/SapkaLabs/TeleVault/issues/27), [server keys and egress](https://github.com/SapkaLabs/TeleVault/issues/21) and [server metadata, search and blobs](https://github.com/SapkaLabs/TeleVault/issues/22). Server security follows the access decision. | Run the whole Windows walkthrough with server authentication on the chosen Compose target and persistent volumes. Kill an account worker, transfer ownership, reject its late write, restart roles and verify capture. Verify local-to-remote copy/cutover, interruption, object integrity, key recovery and search isolation. Repeat on each claimed topology, backend and supported host at its accepted load. |
| External media-to-text | Processor contract, egress/key decision and applicable policy/grants above | Submit only permitted media, exercise a selected provider, bind each result to its workspace, attempt and source revision, and handle duplicates and late/forged callbacks. Show actual retries, cancellation, costs or limits and provenance. Re-run the user journey with live processing updates. |

The first complete product release requires the agreed capabilities across these milestones, including a verified deployment and restore. Other native platforms can qualify individually by repeating the applicable walkthrough and host security/recovery checks. Decide their priority and service envelope separately. The earlier five-workspace, ten-account, 1,000-chat, ten-million-message, 1 TB example is an input to that decision.

## Requirement and scenario coverage

Provenance follows the baseline. U records a user constraint, D a derived criterion, and E a research addition. W1–W3 denote the Windows checkpoints above. A split entry gives the Windows obligation and the remaining complete-product evidence.

| Requirement | Provenance | Where to verify |
| --- | --- | --- |
| R01 Rust-first | U | W1/W3 package and runtime inventory |
| R02 Native browser operation | U | W1/W3 clean launch through removal; qualify each later native target |
| R03 Docker and roles | U | Docker/server persistent deployment and takeover |
| R04 Local and distributed storage | U | W3 private files and verified local move; server backend conformance and key recovery |
| R05 Independent tenants | U | W1–W3 scoped operations and synthetic foreign workspace; multi-user/server positive and negative access |
| R06 Multiple Telegram accounts | U | W2/W3 independent authorization, wait, pause, restart and revocation |
| R07 Browser configuration and Telegram login | U | W2/W3 registration, challenges and pre-capture discovery; repeat on server |
| R08 Chat and sender rules | U | W2 named selection; rules milestone exercises inheritance, conflicts and sender conditions |
| R09 Media rules | U | W2 selected-chat all-media policy; rules/processing deliver configurable transformations |
| R10 Immediate browser updates | U | W1–W3 commit, replay and resync; later provider and server state changes |
| R11 MCP | U | Multi-user/MCP grant and revocation tests |
| R12 External media-to-text | U | Provider submission, authenticated callbacks and source-linked transcript |
| R13 Built-in transcoding | U | Local processing package, verified output and visible failure/cancellation |
| R14 Telegram-like browser reader | U | W2/W3 account chat list, conversation, history, status and settings walkthrough |
| R15 All media and expandable storage | U | W2/W3 no universal cutoff, streamed originals, pressure and verified drive move; remote move later |
| R16 Live configuration | D | W2 desired/applied revisions without login or archive loss; rules and server extend it |
| R17 Durable synchronization and work | D | W1–W3 transaction, crash and retry matrix; repeat with server takeover and external side effects |
| R18 Shared authorization | D | W1–W3 browser/HTTP application operations; MCP and callbacks exercise scoped access when introduced |
| R19 Secrets, audit and recovery | D | W3 DPAPI, redaction and fresh-profile recovery; later membership audit, egress and recoverable keys |
| R20 Captured history and provenance | E with explicit U for captured text/media history | W2/W3 observed edits, deletions, provenance and retained bytes; downstream processing records tool/provider provenance |
| R21 Portable ownership | E | W3 local copy verification; portable ownership milestone settles format, extent and independent restore |

| Baseline scenario | Windows gate | Later completion |
| --- | --- | --- |
| A01 | Fresh browser login and named pre-capture discovery | Repeat in server mode |
| A02 | Two independent accounts, restart and selective reauthorization | Repeat through server worker transfer |
| A03 | Foreign workspace and revoked grant across HTTP, search, jobs, streams and media | Real memberships, MCP, transcripts and callbacks |
| A04 | Selection preview, desired/applied state and stale edit conflict | Explain inherited and ordered rule matches |
| A05 | Committed replay or explicit resnapshot, bounded slow subscriber | Repeat across server processes |
| A06 | Interrupt download, publication and metadata commit; recover verified bytes or tracked orphan | Repeat against remote store |
| A07 | — | Verify playable transcode, actual size and original after failure |
| A08 | — | Provider attempts and forged, delayed, reordered and repeated callbacks |
| A09 | Low space holds downloads and reserves staging room | Include processor scratch space and applicable quotas |
| A10 | Stopped, verified, restartable disk move before cutover | Interrupted remote relocation, reference and retention checks |
| A11 | Overlapping IDs, sender changes and verified group migration; preserve ambiguous identities | Repeat through server/import paths |
| A12 | Show selected-media availability and reason | Policy exclusion, explicit re-evaluation and expired remote media |
| A13 | Fence old local account/work generations | Transfer ownership across server workers and reject late commits |
| A14 | Recover disposable local archive, verify samples and require fresh Telegram authorization | Independent consistent backup and restore across two workspaces and applicable keys |

The next implementation handoff is W1. Completing this decision establishes the Windows design and its test obligations. Release readiness depends on the W3 evidence. Later platform, access, key, backend, processing, policy and export choices remain open on the [Wayfinder map](https://github.com/SapkaLabs/TeleVault/issues/1).
