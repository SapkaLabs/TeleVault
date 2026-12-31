# TeleVault staged delivery and release gates

For current desktop work, the [November 24 decisions](../specs/baseline.md#local-desktop-decisions-2026-11-24) supersede the older walkthrough steps for native tab approval, verified GUI moves, folder permissions and CLI logging. Administrator access uses focused unit tests. The 10M benchmark remains a separate performance workload.

This plan retains the Windows acceptance walkthrough for the [overhaul target](../specs/architecture.md), including [qualified development diagnostics](../specs/windows-diagnostic-logging.md). The Windows MVP build order and completed implementation tickets are historical. Open Windows work follows [final overhaul qualification](#final-overhaul-qualification).

## Windows build order

1. Establish the framework-dependent host, portable worker contract and a synthetic archive fixture. Qualify the .NET Telegram adapter and log writer using disposable inputs.
2. Port archive transactions, SQLite/FTS5 and managed media, durable jobs, Telegram access and capture. Exercise checkpoint recovery and a verified copy of a supported archive.
3. Wire the existing reader/admin protocol and Windows desktop lifecycle, Settings, archive move and logging controls. Demonstrate complete shutdown and restart.
4. The original release order called for synthetic Windows checks and diagnostics, one authorized live account, package publication and later two-account qualification. The [current final qualification](#final-overhaul-qualification) includes both live runs on the finished overhaul.

## Implementation tickets

The two prototype decisions can start alongside the host. The [OpenSpec backlog](../../openspec/README.md#outstanding-work) tracks outstanding work and prerequisites.

- [Qualify a .NET Telegram client at the archive commit boundary](../../openspec/history/issues/78.md)
- [Qualify a .NET file writer for Windows diagnostic retention](../../openspec/history/issues/76.md)

### Windows 11 desktop MVP

- [Build the framework-dependent .NET 11 archive worker and desktop host](../../openspec/history/issues/79.md)
- [Port the archive writer and verified local media store to .NET](../../openspec/history/issues/80.md)
- [Port Telegram account login, protected sessions and capture to .NET](../../openspec/history/issues/81.md)
- [Port recoverable jobs, original media downloads and reader replay to .NET](../../openspec/history/issues/82.md)
- [Serve the existing browser reader and administration from ASP.NET Core](../../openspec/history/issues/83.md)
- [Restore Windows 11 desktop controls, archive moves and orderly shutdown](../../openspec/history/issues/84.md)
- [Implement correlated .NET diagnostics with live GUI and CLI level controls](../../openspec/history/issues/85.md)
- [Qualify the Windows desktop against current product contracts (historical ticket title on GitHub)](../../openspec/history/issues/86.md)
- [Qualify real Telegram interoperability with one authorized account](../../openspec/history/issues/40.md)
- [Publish the qualified Windows MVP package, owner runbook and release record](../../openspec/history/issues/41.md)

### Later deployments

- [Run the shared worker as a headless service with the existing web admin](../../openspec/history/issues/87.md)
- [Add PostgreSQL metadata and independently deployed media storage](../../openspec/history/issues/88.md)

[Choose transcode profiles and external processor contracts](../../openspec/history/issues/14.md) owns future post-capture compression choices.

## Windows acceptance walkthrough

Use independent synthetic accounts A and B with overlapping peer/message identifiers and two accessible chats with the same display name. Seed a foreign workspace through a test fixture. Keep the shipping UI single-owner. Record the result at each boundary so a successful final screenshot cannot hide an earlier loss.

1. **Open and connect.** Launch the package on a clean user profile. Configure app registration in the browser. Complete supported login challenges, reopen the executable during login, cancel and retry, and exercise unsupported challenges and failed logout. Use two synthetic accounts to show that B keeps working when A is paused, disconnected or requires fresh authorization. Exercise real Telegram login, discovery, capture, media, restart and revocation with one authorized account for this release. Record sanitized outcomes. [Telegram contract](../specs/windows-mvp-telegram.md) · [Two-account live run](../../openspec/history/issues/73.md)
2. **Discover and select.** With no archive rows, distinguish both named chats by account and peer. Select one, save the expected policy revision, observe its applied revision, and start live capture alongside accessible backfill. Deselect during a transfer and then reselect. Reject stale edits from a second tab. Old work cannot attach a result after losing authority. The selection, retained originals and Telegram authorization survive the change. [Policy contract](../specs/windows-mvp-policy.md)
3. **Capture and browse.** Follow one scoped message through `abc → abc123 → abc → deletion observed`, including duplicate delivery, media replacement and an unavailable older file. Show each distinct captured transition and each retained original, label unknown source times, and keep ambiguous deletions separate. Older backfill cannot overwrite newer evidence. Account switching, search counts, snippets, byte ranges and history preserve scope. Exercise all eight reader scenarios, including focus during backfill, narrow window, keyboard and zoom. [Archive identity](../specs/windows-mvp-archive.md) · [Reader scenarios](../specs/windows-mvp-ui.md)
4. **Follow commits and restart.** Disconnect the browser at commit, resume after the snapshot high-water mark or explicitly resnapshot, and exercise a slow reader and a pruned, foreign or stale cursor. Trim the event log and verify that captured history remains. Stop before and after the whole-batch transaction. Restore only its last committed checkpoint and required peer state. Exercise gaps, stale generations, duplicate inputs and failed/retried work. Reconcile periodically and after interruption. Show live connection status separately from uncertainty about missed Telegram edits or deletions. [Jobs and events](../specs/windows-mvp-jobs-events.md) · [Coverage decision](../adr/0001-windows-archive-coverage.md)
5. **Interrupt storage.** Stop during download, after immutable publication and before metadata commit. Verify the original or leave work visibly pending, unavailable or tracked for reconciliation. A renewed file reference must identify the same revision. Fill and disconnect a disposable volume. Confirm affected work pauses, unrelated eligible work proceeds where possible, and the backend neither resets the root nor prunes originals. Copy a stopped archive to a larger supported drive, interrupt and resume the copy, verify database identity and referenced file checksums, then cut over. Retain the source until verification. [Storage and relocation](../specs/windows-mvp-storage.md)
6. **Exercise access across the whole path.** Use the production .NET handoff, private archive directory and current-user DPAPI session storage. Execute all six linked browser gates, including default-browser restoration, occupied port and dual-loopback failure, second user/elevation/remote pipe, bounded network writes, persistent replay and authorized range reads. Revoke access during a queued command, active event stream and slow media read. Exercise foreign scope on reads, commands, jobs, files, search and cursors. After refresh, tab closure or the absolute 12-hour limit, reopen access from the executable or the new desktop Open browser button. Backend capture and Telegram login state continue. Verify fresh-profile archive recovery requires new Telegram authorization before source work resumes. [Browser release gates](../specs/local-access.md#browser-protocol-release-gates) · [Windows threat model](../specs/windows-mvp-threat-model.md)

7. **Exercise the desktop lifecycle (A15).** Verify the single control window, confirmed whole-service Stop and Start, authorized browser reopen, tray behavior and real OS end-session cleanup on the packaged application. Move a disposable archive from native Settings, verify the modal progress dialog blocks desktop actions while the service is offline, and read retained history and media after Start. Check the packaged icon in Explorer, the native window and the tray. [Desktop acceptance checks](../specs/desktop-lifecycle.md#proposed-windows-acceptance-checks)

8. **Qualify diagnostics (A16).** Run the six-level filter, correlation, redaction, bounded synthetic rotation, disk pressure and shutdown tests against the desktop candidate. Record the exact provider/plugin configuration and measured retention behavior before first live collection. [Logging tests](../specs/windows-diagnostic-logging.md)

### Evidence required for shipment

- Record the artifact digest, source revision, resolved dependencies/features and redistributed licenses. Original work uses MIT and an independent implementation. Include the exact Windows build, CPU, filesystem, browser version/profile, fixtures, steps, outcomes and observed limitations. Launch on a clean Windows 11 profile with the required .NET 11 shared runtimes installed. Record startup behavior when a required runtime is missing. Read back SQLite WAL, synchronous FULL, foreign keys and packaged FTS5. Exercise schema migration, failure and safe recovery on a disposable copy. [Licensing decision](../../openspec/history/issues/6.md) · [Runtime and transaction ownership](../specs/module-interfaces.md)
- Measure commit-to-display time, backlog progress across both accounts, bounded queue/buffer behavior and restart recovery during the walkthrough. Publish the observed conditions and values. The Windows decision accepts functional evidence on the configuration tested. Broader compatibility and numerical service targets have their own decision.
- Supply a short owner runbook. Walk a tester through first launch, relaunch, pause versus disconnect, finding a coverage warning, storage pressure, verified drive replacement, and restoring with fresh authorization. Exercise replacing/removing the executable folder with archive data retained. Document recovery from an incompatible migration using a verified pre-upgrade copy. Explain the confidentiality of copied local archive files and how to recognize failed or pending Telegram revocation. Exclude Telegram session secrets from archive recovery copies.
- Retain a pass/fail record per gate and distinguish synthetic crash evidence from authorized live interoperability. The [implementation status](../specs/baseline.md#windows-implementation-status) links the Windows browser, reader and recovery evidence and identifies outstanding work, including authorized live Telegram qualification. If an implementation cannot satisfy a selected security or history contract, reopen the owning decision before shipping. [Browser prototype](../../openspec/history/issues/20.md) · [Grammers prototype](../../openspec/history/issues/24.md)

## After the Windows MVP

These milestones describe capabilities and their release gates. Independent design tickets can proceed in parallel. An implementation offering a combination of capabilities inherits the gates of each. Each new interface must repeat the foreign-workspace and revocation checks before it can expose archive data.

| Milestone | Decisions that must precede shipment | Evidence to add |
| --- | --- | --- |
| Rules and local processing | [Advanced rules and retention](../../openspec/history/issues/23.md) and [transcode profiles and processor contracts](../../openspec/history/issues/14.md) | Preview conflicting/unknown sender and media matches, apply new revisions live, explicitly request re-evaluation and keep all-media selectable. Convert a synthetic file, verify playability and actual size, cancel/retry, retain the original on failure and show provenance. Any retirement follows the explicit retention decision. |
| Portable ownership | [Portable export, verification and restore](../../openspec/history/issues/15.md), plus the key contract of each supported deployment | Export a consistent archive, import into a disposable destination, verify revisions, originals, scoped ownership and permitted metadata, detect a missing or altered object, and recover from interruption. Exercise an independent backup and restore with separately protected keys where required. Record measured loss window and restore time. |
| Multi-user access and MCP | [Application-user and MCP grants](../../openspec/history/issues/19.md) | Two workspaces with overlapping identifiers use the browser, HTTP and selected MCP transports. Revoke membership or a client grant during access. Deny subsequent protected reads and mutations, including snippets, cursors, jobs and media. Preserve account independence and audit the administrative action. |
| Docker/server and remote storage | [Later support envelope](../../openspec/history/issues/27.md), [server keys and egress](../../openspec/history/issues/21.md) and [server metadata, search and blobs](../../openspec/history/issues/22.md). Server security follows the access decision. | Run the whole Windows walkthrough with server authentication on the chosen Compose target and persistent volumes. Kill an account worker, transfer ownership, reject its late write, restart roles and verify capture. Verify local-to-remote copy/cutover, interruption, object integrity, key recovery and search isolation. Repeat on each claimed topology, backend and supported host at its accepted load. |
| External media-to-text | Processor contract, egress/key decision and applicable policy/grants above | Submit only permitted media, exercise a selected provider, bind each result to its workspace, attempt and source revision, and handle duplicates and late/forged callbacks. Show actual retries, cancellation, costs or limits and provenance. Re-run the user journey with live processing updates. |

The first complete product release requires the agreed capabilities across these milestones, including a verified deployment and restore. Other native platforms can qualify individually by repeating the applicable walkthrough and host security/recovery checks. Decide their priority and service envelope separately. The earlier five-workspace, ten-account, 1,000-chat, ten-million-message, 1 TB example is an input to that decision.

## Requirement and scenario coverage

Provenance follows the baseline. U records a user constraint, D a derived criterion, and E a research addition. W1–W3 identify the inherited first-message, local workflow and qualification scenarios. A split entry gives the Windows obligation and the remaining complete-product evidence.

| Requirement | Provenance | Where to verify |
| --- | --- | --- |
| R01 C# and .NET 11 | U | Windows 11 framework-dependent startup, SDK and shared runtime inventory |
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
| R22 Development diagnostics | U | A16 before the first one-account collection |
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
| A15 | Desktop controls, blocking archive move and OS shutdown | Repeat OS lifecycle checks on each later desktop |
| A16 | Six-level diagnostics, privacy, launch correlation and bounded storage before first collection | Verify again under each later service identity |

Start with the framework-dependent host and the two qualification decisions in the [implementation batch](#implementation-tickets). The [final overhaul candidate](#final-overhaul-qualification) carries the synthetic and live checks. Later deployment and processing decisions are tracked on the [Wayfinder map](../../openspec/history/issues/1.md).

## Final overhaul qualification

The owner authorized Part 1 before #41 closes and moved the open Windows MVP work to Part 5. Record results against one final Windows overhaul candidate and the current baseline. Apply the [Windows-only qualification scope](../adr/0009-windows-only-mvp-desktop-qualification.md). Record long-duration diagnostics and additional desktop platforms as [post-MVP validation work](#post-mvp-validation-work). Keep sanitized evidence and track failed checks.

The [Part 5 qualification record](../../qualification/overhaul-part5/README.md) gives the candidate digests, synthetic comparison, Windows walkthrough, threat-model outcomes and remaining gates. The [owner runbook](../implementation/windows-owner-runbook.md) covers launch, account control, archive move and recovery.

| Ticket | Evidence on the final candidate |
| --- | --- |
| [#86 Windows qualification](../../openspec/history/issues/86.md) | Apply the Windows acceptance walkthrough, six browser protocol gates, desktop lifecycle, storage/recovery, diagnostics and threat-model verification to the product contracts. The old implementation may supply comparative performance data and synthetic scenarios. |
| [#40 One-account live Telegram qualification](../../openspec/history/issues/40.md) | After synthetic and diagnostics gates pass, exercise authorized login, discovery, selection, capture, original download, restart/recovery and revocation with one live Telegram account. |
| [#73 Two-account live Telegram qualification](../../openspec/history/issues/73.md) | Exercise live independence for two authorized accounts, including pause, restart, account-specific waits or failures and revocation. Keep unrelated capture and final evidence scoped. |
| [#41 Release record and package](../../openspec/history/issues/41.md) | Evaluate the qualified package, digest, runtime prerequisites, license inventory, owner runbook and release evidence after #86, #40 and #73. |

Also account for the other tickets that were open when Part 1 began. Review the current design and record the result or the reason a check is outside the final candidate's delivery scope. Use runtime checks for any foundation behavior delivered here. The deferred-feature gates remain attached to those features.

| Other open tickets at the start of Part 1 | Part 5 review |
| --- | --- |
| [#1 Decision map](../../openspec/history/issues/1.md) | Trace the final implementation, accepted decisions and remaining owners. |
| [#19 Access and MCP](../../openspec/history/issues/19.md) | Exercise membership and scoped operations delivered by the foundation. Record deferred sign-in and MCP checks separately. |
| [#14 Profiles and processors](../../openspec/history/issues/14.md), [#21 Keys and egress](../../openspec/history/issues/21.md), [#23 Rules and retention](../../openspec/history/issues/23.md) | Check the documented interfaces and outstanding product decisions. Verify the existing secret, capture and original-retention behavior. |
| [#15 Portable ownership](../../openspec/history/issues/15.md), [#22 Provider conformance](../../openspec/history/issues/22.md), [#88 PostgreSQL and remote media](../../openspec/history/issues/88.md) | Verify supported local recovery and SQLite conformance. Record the remaining portable and distributed gates. |
| [#27 Support envelope](../../openspec/history/issues/27.md), [#87 Headless deployment](../../openspec/history/issues/87.md) | Record the tested desktop environments and display-free composition evidence, plus the outstanding server deployment gates. |

## Post-MVP validation work

Track the following validation work after the Windows MVP. [ADR 0009](../adr/0009-windows-only-mvp-desktop-qualification.md) records the sequencing decision. These entries define work to validate, with platform/version support still owned by [#27](../../openspec/history/issues/27.md).

| Follow-up work | Owner | Evidence |
| --- | --- | --- |
| [Qualify a Linux desktop package](../../openspec/history/issues/104.md) | Desktop/Platform and release maintainers | Smoke-test on Ubuntu x64 in WSLg, then use a full supported Linux desktop session with the default browser. Record the native lifecycle and browser gates, tray/no-tray behavior, owner-only handoff, secret-store failures, archive move and recovery. |
| [Qualify a macOS desktop package](../../openspec/history/issues/103.md) | Desktop/Platform and release maintainers | Use a verified Apple Silicon Mac and selected macOS release. Record packaging/default browser, native lifecycle, owner-only handoff, secret protection, archive move and recovery. |
| [Run diagnostics at production duration](../../openspec/history/issues/106.md) | Diagnostics and release maintainers | Run the sustained TRACE and live UTC date rollover checks across active and idle logging, restart and drain. Measure aggregate retention, oldest-first cleanup, peak bytes, pressure and cleanup/flush delay with synthetic data. Use the [logging specification](../specs/windows-diagnostic-logging.md#framework-decision-and-qualification) and the historical [#85 diagnostics work](../../openspec/history/issues/85.md) as inputs. |
