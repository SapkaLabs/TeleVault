# Product baseline

Updated for the owner-approved .NET 11 rewrite. The product requirements below apply to the new implementation. Earlier dated decisions document how the reference build reached parity.

## Windows implementation status

The Windows Rust build through [f108a00](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b) is the behavioral reference. It implements browser login and discovery, independent account controls, live capture and backfill, history, retained originals, SQLite/FTS5 search, replay, packaged reader and interrupted-work recovery. It also implements the singleton control window, tray and browser reopen, confirmed service Stop/Start, blocking archive moves, icon and OS end-session drain. [Desktop changes](https://github.com/SapkaLabs/TeleVault/compare/cec3c4c...f108a00) · [Capture](https://github.com/SapkaLabs/TeleVault/pull/49) · [Recovery](https://github.com/SapkaLabs/TeleVault/pull/55)

The .NET MVP must reproduce these behaviors on Windows 11, with the existing web reader/admin interface, plus qualified diagnostic logging before the first one-account live collection. The new development deliverable depends on installed .NET 11. Headless service delivery, PostgreSQL, remote media stores, post-capture compression and two-account live qualification follow the desktop MVP. [Architecture](architecture.md) · [Diagnostics](windows-diagnostic-logging.md) · [Release walkthrough](../planning/staged-delivery.md)

For cutover, preserve the existing archive, media revisions and bytes, account/chat selections, pause states and last committed checkpoints. The owner accepts a fresh Telegram sign-in when protected Rust authorization cannot be reused. Keep the retained archive readable and source work paused until the same Telegram identity is verified. Preserve the original archive during conversion, validate a disposable copy and document rollback. No access to an actual owner archive or live credentials is needed to implement or qualify the synthetic cutover.

## Origin and scope

The user used Telegram-Archive and found that a viewer without straightforward browser-driven Telegram login, chat discovery, and backup policy management was insufficient. An optional control-panel addon was considered first. The subsequent explicit request superseded that approach with a new Rust-first project.

The user accepted the architectural direction and requested a repository, upstream feature/logic research, broader project research, baseline specifications, and a Wayfinder prompt. This preparation does not authorize production migration or starting the application build.

The original archive preference was messages plus **all media for selected chats**. Chat selection and Telegram login were deliberately deferred. No actual account, chat list, or credentials belong in this specification. Earlier Proxmox provisioning and clustering discussions are deployment context, not features of this product.

## MVP sequencing clarification (2026-11-12)

The user prioritizes a usable MVP as soon as possible: Windows-only testing and launch through an executable, retaining the browser interface. Other platforms and Docker/server delivery stay in the product plan rather than blocking the Windows MVP. The proposed larger workload envelope belongs in later planning; it is not an MVP acceptance target or an established capacity guarantee.

The user confirmed the MVP feature boundary in [Choose release platforms, workload envelope and service targets](https://github.com/SapkaLabs/TeleVault/issues/2): one local owner/workspace, multiple connected Telegram accounts, browser-driven Telegram login, chat discovery and selection by name, local text/all-media capture, live archive viewing, pause/resume and restart recovery. Ordinary Telegram cloud chats are included; secret-chat support is deferred.

The owner subsequently chose one authorized Telegram account for the first Windows live qualification so collection can begin with their available account. Keep multi-account support and synthetic isolation checks in the MVP. Live verification of independence across two accounts follows the release. [One-account release check](https://github.com/SapkaLabs/TeleVault/issues/40) · [Deferred two-account check](https://github.com/SapkaLabs/TeleVault/issues/73)

The framework-dependent Windows 11 development output contains the executable, libraries and reader assets. The developer installs .NET 11 on the desktop. Record the Windows build, CPU and installed shared framework versions used for the walkthrough. [Build contract](architecture.md#development-build)

MCP, transcoding, external transcription, advanced rules, remote storage and multi-user administration follow the MVP. Preserve workspace ownership, independent Telegram-account/session identity and durable state in the foundation so these capabilities can extend it. Their full implementations and distributed deployment tests must not become prerequisites to the Windows MVP.

Derived MVP acceptance evidence is the approved workflow on the documented Windows test configuration: executable launch and browser setup; two independent account lifecycles; named chat selection before capture; text/media capture and live viewing; visible pause/resume and recoverable interrupted work. Reuse applicable portions of A01/A02/A05/A06/A09/A11 without imposing the entire later-stage scenario suite. Exact local authentication, source checkpoint/recovery, low-disk handling and packaging mechanisms remain their respective technical decisions. No numerical latency, capacity or recovery-time commitment was accepted for the MVP.

This changes delivery order, not the provenance of the requirements below. Long-term requirements remain recorded; planned complete-product scenarios are not automatically all Windows MVP release gates. The Wayfinder invocation still produces a design and staged plan rather than authorizing production implementation or deployment.

## Licensing and reuse decision (2026-11-12)

The user selected MIT and no direct upstream code reuse in [Choose TeleVault licensing and permitted upstream reuse](https://github.com/SapkaLabs/TeleVault/issues/6). Original TeleVault code and documentation use the root [MIT license](../../LICENSE); the Rust application is independently implemented. Do not copy, adapt or translate the GPL reference source or tests into MIT application material. Keep the attributed snapshot unchanged under its own license.

Dependencies and bundled helper binaries retain their own terms and notices; selecting MIT is not a blanket license for a future package. Record source/version/license provenance for incorporated components as described in [third-party notices](../../THIRD_PARTY_NOTICES.md). Exact FFmpeg/codec packaging is later-stage work because transcoding is deferred from the MVP.

## Local access and account controls (2026-11-12)

The user delegated the simplest local access approach that preserves security and approved the account-control meanings in [Choose workspace access, Telegram ownership and MCP permissions](https://github.com/SapkaLabs/TeleVault/issues/7). The selected direction uses a legitimate executable launch to authorize a browser session, with a loopback-only backend and one local owner/workspace. It adds no separate TeleVault password; it retains authentication and browser-origin/CSRF controls. Exact transport, timeout and protected-storage mechanisms remain technical security decisions rather than proven safeguards.

A capture pause retains Telegram authorization and archive state. Account disconnection stops capture and revokes TeleVault's Telegram session, retaining the archive; unconfirmed revocation remains visibly pending/failed. Archive deletion is a separate confirmed action. Each Telegram account is controlled independently. See the [local access specification](local-access.md) for the selected behavior, trust boundary and proposed verification evidence.

Browser lifecycle clarification (2026-11-17): the user accepted reopening the executable after refreshing/closing the tab or reaching a 12-hour browser-access limit. Capture and Telegram authorization continue in the existing backend. [Prototype Windows browser authorization and local handoff](https://github.com/SapkaLabs/TeleVault/issues/20) records the verdict; [selected protocol and release gates](local-access.md#accepted-browser-behavior-and-selected-protocol-direction-2026-11-17) distinguish derived mechanisms and bounded evidence from the still-required production checks. No remaining security check is waived.

## Windows MVP security and recovery (2026-11-12)

The user approved Windows user-scoped protection for Telegram secrets, a private local data folder without application-level encryption of the whole archive, and fresh Telegram login after losing the Windows profile or moving PCs. This resolves the MVP protection/recovery policy in [Choose threat boundaries, encryption and key recovery](https://github.com/SapkaLabs/TeleVault/issues/8); see the [Windows MVP threat model](windows-mvp-threat-model.md) for the boundaries and planned checks.

Use current-user Windows DPAPI for actual persisted client authorization, not a machine-wide key or a plaintext SDK session database hidden behind an encrypted configuration file. Keep archive data and account provenance recoverable independently of the old Telegram authorization. Protect the per-user data directory and keep secrets out of logs, launch URLs and archive recovery copies.

Messages, metadata/search and media remain ordinary files/records in that private directory. Copied data is readable without destination/disk encryption, and offline/stolen-disk protection depends on verified Windows volume encryption; it is not assumed enabled. The MVP does not promise protection from a compromised owning profile, administrator or browser, nor portable Telegram-session export.

Concrete browser credential transport and protected local handoff now have a selected direction and bounded prototype evidence; the remaining [browser release gates](local-access.md#browser-protocol-release-gates) must be carried into interface/delivery acceptance. Policy approval is not a security test. Server/remote encryption, provider egress and broader key-recovery mechanisms remain later-stage choices.

## Windows MVP storage (2026-11-12)

The user agreed to SQLite for archive/configuration/work records, FTS5 for text search and managed local media files in [Choose native and server metadata, search and blob implementations](https://github.com/SapkaLabs/TeleVault/issues/11). Default to a private Windows-profile archive folder and allow another suitable local folder/drive during setup; archive data remains separate from the executable. Network/shared and cloud-synced database folders are unsupported for the MVP.

The [local storage specification](windows-mvp-storage.md) records the derived ownership, publication, pressure and recovery rules. Missing/full storage must fail visibly without resetting the archive or automatically deleting retained media. A documented offline copy/verify/cutover procedure supports a larger drive. The Windows evidence is recorded above. PostgreSQL and separately deployable remote media storage are required later targets. The remote product and conformance matrix remain open.

On 2026-11-20 the owner required **native desktop Settings** to configure the database location. The GUI must let the owner select a folder and move the archive without a console. Confirmation starts a blocking desktop progress dialog. The whole service must stop before copying and stay offline through verification and cutover. The CLI remains supported. The Rust reference implements the native move and retains the CLI. [Required folder change workflow](windows-mvp-storage.md#change-the-folder-in-native-desktop-settings)

## Captured history clarification (2026-11-12)

The user explicitly requires full captured edit history for messages and media, including deletion observations. Preserve each distinct observed transition in append-only history and derive the current view from it: a synthetic message can retain `abc`, then `abc123`, then a source-deletion observation under the same scoped message identity. Media replacements/removals likewise retain earlier observed revisions and any already captured bytes. Ordinary source changes do not overwrite that history or delete its referenced originals.

Record observation time separately from source-provided timestamps; do not invent a source edit/deletion time when it is unknown. Retrying delivery of the same source transition must not create a fake edit, while a genuinely later transition back to earlier content must remain a new observation. Exact identity, ordering and projection contracts remain in [Choose archive identity, observed revisions and checkpoint invariants](https://github.com/SapkaLabs/TeleVault/issues/12).

The user also approved deselection stopping new capture and pausing unfinished downloads, while retaining archived content and progress; reselecting resumes work and checks accessible gaps. These changes apply live without losing Telegram authorization. After clarification, the user approved initial selection starting immediate live capture plus backfill of all currently accessible older messages/media, with live work prioritized. [Choose policy precedence, live application and retention semantics](https://github.com/SapkaLabs/TeleVault/issues/10) records the decision; the [MVP policy contract](windows-mvp-policy.md) defines the selected behavior and derived checks.

This is a new explicit user clarification of the history portion of R20, which originally entered as evidence-informed scope. It does not claim Telegram exposes edits/deletions from before capture or during unobserved intervals. Earlier media bytes that were never acquired may be unavailable; record that state instead of substituting a newer media version. The requirement fits the selected SQLite archive and does not itself select a broker or event-sourcing framework.

## Telegram transport and provisioning clarification (2026-11-16)

The account module retains owner-supplied application registration, browser code/2FA login, per-account protected sessions, explicit coverage uncertainty and periodic reconciliation. The Rust implementation used stock Grammers. Select the .NET adapter against the same durability and isolation requirements. [Telegram contract](windows-mvp-telegram.md)

## Main interface clarification (2026-11-17)

The user explicitly wants TeleVault's main interface to recreate, to a reasonable degree, the familiar Telegram Web experience, using Telegram-Archive's viewer as another behavioral and visual reference. This strengthens R14 from a secondary resemblance preference to the main UI direction. It does not require pixel-perfect reproduction or change the priority of a usable Windows MVP.

Adapt the interface to archive browsing and application administration, including account-related controls and browser settings for credentials/tokens and configuration. Exact navigation, screen layouts, settings categories and the handling of archive-specific states remain design proposals to establish through UI research and review. Follow the existing secret-handling contracts rather than treating credentials as ordinary readable configuration.

The [Telegram-style UI research](https://github.com/SapkaLabs/TeleVault/blob/19b3c716ca596e1f7e88d2ece11257bfb565fb49/docs/research/telegram-style-ui.md) records pinned source and published-image observations, a proposed account/chat/conversation/detail layout, settings categories and synthetic acceptance scenarios. These recommendations remain D; research does not approve an exact screen design or establish runtime behavior.

Following the user's delegation on 2026-11-17 to settle routine specification choices and ask only at serious trade-offs/blockers, the agent selected the [Windows reader and settings specification](windows-mvp-ui.md) in [Choose Telegram-style reader navigation and configuration flows](https://github.com/SapkaLabs/TeleVault/issues/25). It defines account-scoped reading, contextual history/media, discovery, capture status and sectioned configuration with observable acceptance scenarios. These are D decisions under delegated authority, not additional user answers or implemented/tested UI claims. Reversible presentation choices remain delegated; scope, security, isolation and retained-history constraints remain binding.

Preserve the accepted multiple-connected-account MVP foundation and separate account archive views. The user's mention of future multi-account support motivates an extensible interface; it does not explicitly withdraw the already agreed MVP account behavior or bring later multi-user/workspace administration forward. Visual and behavioral inspiration does not change the independent MIT implementation/no upstream code adaptation decision.

## Requirement provenance

On 2026-11-20 the owner amended R02. The local application must show one control window, run as a singleton, start its internal service on launch, provide Start/Stop and Open browser controls, send both Close and Minimize to the tray, disable Maximize, and handle OS shutdown with durable cleanup. The owner clarified that Stop requires confirmation and shuts down the whole local service, including the browser reader. The native window owns desktop lifecycle controls and archive-folder Settings. [Desktop behavior and proposed checks](desktop-lifecycle.md)

Durable-work clarification (2026-11-17): the user accepted automatic retries with increasing delays, visible Needs attention outcomes for persistent unexpected failures and manual Retry; known waits resume only when resolved and explicit pauses stay paused. They also accepted a bounded recent browser notification log, replay on reconnect when retained, and automatic authorized snapshot refresh when replay has expired. Notification pruning never prunes captured history/media. The [jobs and browser catch-up contract](windows-mvp-jobs-events.md) records these choices and derived engineering defaults; [the decision ticket](https://github.com/SapkaLabs/TeleVault/issues/13) is authoritative. Default counts/timings are implementation settings requiring validation, not user-specified performance targets or completed tests.

Archive identity clarification (2026-11-17): the user accepted separate account archive views for the MVP, visible “Deleted in Telegram” markers with prior content/media in history, and continued capture through verified accessible chat migrations without conflicting explicit selections. The [archive identity contract](windows-mvp-archive.md) records these choices and derived identity/revision/checkpoint obligations; [the decision ticket](https://github.com/SapkaLabs/TeleVault/issues/12) is authoritative. This does not weaken retained-history requirements or promote implementation evidence that has not run.

`U` = explicitly requested by the user. `D` = derived design requirement from the accepted architectural discussion, subject to Wayfinder refinement. `E` = evidence-informed addition proposed after inspecting upstream; not silently promoted to a user commitment.

| ID | Origin | Requirement | Completion evidence |
|---|---|---|---|
| R01 | U, amended | Implement the worker and desktop host in C# on .NET 11. Keep the current web reader/admin interface. Development uses installed .NET 11. | Build and launch framework-dependent output on Windows 11 and exercise the parity walkthrough. |
| R02 | U, amended 2026-11-20 | Run locally with a browser reader and one native desktop control window for service, browser and tray actions. | Document and test installation, browser setup, restart and uninstall on supported systems. Exercise desktop controls and OS shutdown in A15. |
| R03 | U | Support a headless archive worker as an OS service, controlled through the same web admin interface. Allow Docker deployment with independent database and media services. | After MVP, run without a desktop session and verify service lifecycle, authorization and independent persistence. |
| R04 | U | Support independently configured metadata and binary storage. Use SQLite plus managed files locally and PostgreSQL plus durable remote media storage for larger installations. | Exercise the shared archive contracts against real supported providers at their delivery stage. |
| R05 | U | Multi-tenant operation. | Two workspaces cannot access each other's content, credentials, events, jobs, search, or blobs through any supported interface. |
| R06 | U | Connect more than one Telegram account. | Two connected accounts operate concurrently with independent login, pause, rate-limit, and recovery state. |
| R07 | U | Configure accounts and perform Telegram login server-side through the browser. | First-run login, code/2FA flow, error recovery, session persistence, and disconnect work without shell commands. |
| R08 | U | Select channels, users, and chats with flexible rules. | Discover accessible chats by name before capture; select chats and sender filters without requiring numeric IDs. |
| R09 | U | Support media rules, including later reduced-quality transcoding and post-capture compression of selected stored media under an explicit policy. | A07 exercises a verified derivative and records actual savings while preserving the original on failure. |
| R10 | U | Browser receives fresh updates immediately. | Committed messages and processing state are pushed without manual refresh; reconnect catches up or explicitly resynchronizes. |
| R11 | U | Provide an MCP server. | An MCP client can access authorized archive capabilities; unauthorized workspace and administrative requests fail. |
| R12 | U | Integrate third-party media-to-text processing. | At least one selected provider works through the common connector contract; results are linked to source media. |
| R13 | U | Built-in media transcoder. | Installation packages the transcoder integration; jobs can progress, fail, retry, and be cancelled visibly. |
| R14 | U | Use a familiar Telegram Web-like main interface, informed by Telegram-Archive and adapted for archive browsing, account controls and application settings; pixel-perfect reproduction is not required. | Review the chat-list/conversation/media navigation and archive-specific states against the UI direction; retain a usable Windows MVP before fine visual polish. See the dated clarification above. |
| R15 | U, amended 2026-11-20 | Preserve all-media capture in chosen chats and allow the owner to configure the archive location in native desktop Settings. | Keep all-media capture free of hidden universal cutoffs. Exercise explicit quotas/free-space policy and a verified folder move through the GUI. Confirm retained media opens after restart. |
| R16 | D | Apply normal configuration changes live, retaining Telegram authorization and archive content. | Saved and applied configuration revisions are visible; routine policy changes require no container recreation. |
| R17 | D | Durable synchronization and processing recover after interruption. | Injected crashes and retries preserve checkpoints, avoid duplicate logical records, and expose incomplete work. |
| R18 | D | Share authorization and application behavior across UI, HTTP, MCP, and callbacks. | Contract tests exercise identical permissions and commands through the supported entry points. |
| R19 | D | Protect credentials and sessions; provide auditability and recoverable key management. | Secrets are encrypted and redacted; role changes and administrative actions audited; recovery is exercised. |
| R20 | E; U history clarification (2026-11-12) | Preserve full captured text/media change history, including deletion observations, as explicitly clarified above. Meaningful metadata and processing provenance remain evidence-informed additions. | Distinct observed revisions and source deletions survive re-ingestion without overwriting prior observations/media; duplicate delivery does not create fake history; availability states remain explicit. |
| R21 | E | Provide export/import and archive verification appropriate to long-term ownership. | A defined portable export/import path and metadata/blob verification exercise are specified before claiming archival completeness. |
| R22 | U | Provide detailed diagnostics before the first live collection, with selectable severity, launch/version correlation, and library-managed rotation and expiry. | Exercise native GUI and CLI level changes, seven-day and 2 GB oldest-first retention, and TRACE privacy on a synthetic Windows archive. [Diagnostic logging specification](windows-diagnostic-logging.md) |

## User journeys

1. **First local use:** start the application, open its loopback browser address, establish an application identity, connect Telegram, browse accessible chats, choose capture/media policies, and start synchronization. Browser closure does not stop the backend.
2. **Add another account:** authenticate it independently, inspect its available chats, and assign policies without disturbing existing sessions. Adding an account does not automatically archive every chat.
3. **Change policy:** preview matches and effective settings, save a new revision, observe which workers applied it, and choose whether existing content should be re-evaluated. A normal edit does not imply deleting old content.
4. **Follow capture:** see message text after commit while downloads, thumbnails, transcoding, and transcripts update independently. UI distinguishes Telegram backoff, paused work, storage pressure, and actual failures.
5. **Recover:** restart a worker or machine; persistent authorization, jobs, history positions, and media publication recover. Replaying the same source event produces one logical archive change.
6. **Expand storage:** provision a larger disk or remote store, copy and verify objects, cut over references, then retire the prior store after validation. A disconnected mount is not treated as mass deletion.
7. **Use an assistant:** authorize an MCP client for the permitted workspace and operations; search and inspect archive data under the same permissions as the browser.

## Acceptance scenarios for the first complete vertical slice

These scenarios specify observable behavior, not a required internal framework. Numeric performance thresholds and the release/platform matrix remain decisions. They may span several implementation milestones.

- **A01 (R02/R07/R08):** a fresh install supports browser login and chat discovery with an empty archive. Users do not need another tool to look up chat IDs.
- **A02 (R06/R07/R19):** two accounts survive a backend restart without re-entering Telegram codes. A revoked Telegram session affects only its account and prompts reauthorization.
- **A03 (R05/R18):** workspace B cannot read A's messages, guessed blob IDs, transcripts, event cursors, jobs, or configuration through HTTP or MCP. Revoking access invalidates active subscriptions and future media reads.
- **A04 (R08/R09/R16):** a policy preview names its matching rule and inherited overrides; save/apply displays revisions. Conflicting concurrent edits cannot silently overwrite each other.
- **A05 (R10/R17):** a message event committed while a browser disconnects is recovered on reconnection, or the browser receives an explicit snapshot-resync instruction. Slow subscribers do not cause unbounded memory growth.
- **A06 (R17):** crash during download, after blob upload, and before metadata completion; restart never publishes a partial object as complete. Abandoned objects are tracked for safe cleanup.
- **A07 (R09/R13):** transcode a synthetic video using a selected size/quality profile; verify playable output, dimensions/duration and actual size. A failed conversion retains the original. A larger derivative is reported rather than falsely claimed to save space.
- **A08 (R12/R18/R19):** duplicate, delayed, forged, and out-of-order connector callbacks cannot change another workspace's job or overwrite a newer result. Provider submission retries use stable attempt identity.
- **A09 (R15/R17):** insufficient space pauses applicable downloads/transforms before exhausting the volume, reserves temporary-work space, and displays a reason; recovery behavior is explicit.
- **A10 (R04/R15):** local-to-remote and disk-to-disk copy verify checksums before switching; interrupted migration resumes; deletion waits for valid references and retention conditions.
- **A11 (R08/R20):** two accounts observing a chat and identical message numbers from distinct chats remain correctly scoped. Sender identity changes and group-to-supergroup migration do not merge unrelated history.
- **A12 (R09/R20):** excluded media retain discoverable metadata and a reason where capture policy permits it; relaxing a download rule can enqueue a re-evaluation without pretending Telegram will still have the file.
- **A13 (R03/R17):** in server mode, a worker loses account ownership and stops writes; another worker resumes with a newer ownership generation. The old worker cannot commit late results.
- **A14 (R19/R21):** recover a disposable archive from metadata, blobs, and separately protected keys; verify representative messages and media. Replication alone is not counted as backup.
- **A15 (R02/R15/R17/R19)** — Run the [desktop lifecycle checks](desktop-lifecycle.md#proposed-windows-acceptance-checks) against the packaged executable, including a native Settings folder move and a real OS end-session event during active work.

- **A16 (R22)** — Verify six thresholds and live GUI/CLI controls, private correlated records, age and aggregate size independently across launches, bounded shutdown and TRACE privacy before the one-account live run. [Diagnostic checks](windows-diagnostic-logging.md)

## Policy semantics to decide explicitly

Capture, download, transformation, retention, and external-processing permission are separate decisions. The MVP selects chats explicitly per connected account, captures all accessible senders/text/media, starts live capture plus accessible-history backfill, and preserves full captured message/media history. Account pause/disconnect and safe storage/work admission restrict activity. The [MVP policy contract](windows-mvp-policy.md) records live revision/application and deselection semantics.

For later advanced policies, workspace defaults, account overrides, chat overrides and ordered conditional rules remain a proposed hierarchy. Wayfinder must still settle advanced precedence, tie-breaking, missing/unknown sender conditions and whether exceptions override or restrict inherited rules; this proposal is not silently implemented as the MVP default.

An example requirement is: selected chats keep all text and media metadata, download photos and voice notes, produce smaller versions of large videos, transcribe voice notes through an allowed provider, and optionally retire originals after a verified derivative and a grace period. This example is not the shipped default. The user's earlier preference remains all media for explicitly selected chats.

Newly discovered chats should be reviewable before automatic inclusion unless an explicit dynamic selector authorizes them. Telegram chat folders are an optional selector, not a required workaround for missing browser selection.

## Limitations the product must communicate

- Only accessible Telegram data can be captured. Earlier edits, deletions, expired media, or messages missed during access loss may be unrecoverable.
- Telegram session persistence and application-user authentication are separate lifecycles.
- Secret-chat support requires a separate capability decision; it is not implicitly covered by ordinary cloud-chat archiving.
- Reduced-quality derivatives are not lossless originals. Retention choices must make that visible.
- Live UI delivery begins after source receipt and database commit. Historical downloads and external processing can take longer.
- Local browser access requires an authorized launch and origin checks. The Open browser button follows the [local access contract](local-access.md).

## Boundaries and open decisions

The initial product is a browser archive and reader with a native lifecycle control window. Sending Telegram messages, joining chats automatically, a native archive reader, pixel-perfect Telegram cloning, billing, Kubernetes operators, and custom codec/storage engines are outside the proposed first release.

The .NET Windows design preserves protected Telegram authorization, scoped SQLite/FTS5 and local media, selected-chat capture and retained observations. Headless hosting, PostgreSQL and durable remote blobs are later delivery commitments. Remote provider selection, service access, compression profiles and restore targets remain later decisions. [Wayfinder decision map](https://github.com/SapkaLabs/TeleVault/issues/1)

See [architecture](architecture.md) for candidate answers and decision questions. The earlier two-port addon idea is historical context, not a requirement for this replacement to expose two ports or retain the old app.
