# Product baseline

Prepared: 2026-11-10. Status: baseline for Wayfinder; not a claim that architecture decisions or implementation are complete.

## Origin and scope

The user used Telegram-Archive and found that a viewer without straightforward browser-driven Telegram login, chat discovery, and backup policy management was insufficient. An optional control-panel addon was considered first. The subsequent explicit request superseded that approach with a new Rust-first project.

The user accepted the architectural direction and requested a repository, upstream feature/logic research, broader project research, baseline specifications, and a Wayfinder prompt. This preparation does not authorize production migration or starting the application build.

The original archive preference was messages plus **all media for selected chats**. Chat selection and Telegram login were deliberately deferred. No actual account, chat list, or credentials belong in this specification. Earlier Proxmox provisioning and clustering discussions are deployment context, not features of this product.

## Requirement provenance

`U` = explicitly requested by the user. `D` = derived design requirement from the accepted architectural discussion, subject to Wayfinder refinement. `E` = evidence-informed addition proposed after inspecting upstream; not silently promoted to a user commitment.

| ID | Origin | Requirement | Completion evidence |
|---|---|---|---|
| R01 | U | Use Rust for as much of the system as practical; React or a comparable browser frontend is acceptable. | Dependency and process inventory explains non-Rust runtime dependencies. |
| R02 | U | Run natively on a local machine with a browser interface and no native desktop shell. | Install, start, browser setup, restart, and uninstall documented and tested on agreed operating systems. |
| R03 | U | Run in Docker, supporting separate core/archive/media/storage roles where useful. | Reproducible Compose deployment with persistent data; worker restart does not lose archive state. |
| R04 | U | Secure local or distributed storage, including blob storage. | The same archive operations pass against local and chosen remote storage implementations; access and recovery tests included. |
| R05 | U | Multi-tenant operation. | Two workspaces cannot access each other's content, credentials, events, jobs, search, or blobs through any supported interface. |
| R06 | U | Connect more than one Telegram account. | Two connected accounts operate concurrently with independent login, pause, rate-limit, and recovery state. |
| R07 | U | Configure accounts and perform Telegram login server-side through the browser. | First-run login, code/2FA flow, error recovery, session persistence, and disconnect work without shell commands. |
| R08 | U | Select channels, users, and chats with flexible rules. | Discover accessible chats by name before capture; select chats and sender filters without requiring numeric IDs. |
| R09 | U | Configure media rules, including reduced-quality transcoding. | Per-scope media rules select download and transformation behavior; example video compression policy is demonstrated. |
| R10 | U | Browser receives fresh updates immediately. | Committed messages and processing state are pushed without manual refresh; reconnect catches up or explicitly resynchronizes. |
| R11 | U | Provide an MCP server. | An MCP client can access authorized archive capabilities; unauthorized workspace and administrative requests fail. |
| R12 | U | Integrate third-party media-to-text processing. | At least one selected provider works through the common connector contract; results are linked to source media. |
| R13 | U | Built-in media transcoder. | Installation packages the transcoder integration; jobs can progress, fail, retry, and be cancelled visibly. |
| R14 | U | Telegram-like viewer UX is desirable but secondary. | Chat list, conversation, media and progress views are usable before visual fidelity work. |
| R15 | U | Preserve the ability to archive all media in chosen chats; storage will grow later. | No hidden universal media cutoff; explicit quotas/free-space policy and a verified storage relocation procedure. |
| R16 | D | Apply normal configuration changes live, retaining Telegram authorization and archive content. | Saved and applied configuration revisions are visible; routine policy changes require no container recreation. |
| R17 | D | Durable synchronization and processing recover after interruption. | Injected crashes and retries preserve checkpoints, avoid duplicate logical records, and expose incomplete work. |
| R18 | D | Share authorization and application behavior across UI, HTTP, MCP, and callbacks. | Contract tests exercise identical permissions and commands through the supported entry points. |
| R19 | D | Protect credentials and sessions; provide auditability and recoverable key management. | Secrets are encrypted and redacted; role changes and administrative actions audited; recovery is exercised. |
| R20 | E | Preserve observed edits/deletions, meaningful media metadata, and processing provenance. | History and unavailable/filtered/pending/failed distinctions survive re-ingestion; retention semantics are decided explicitly. |
| R21 | E | Provide export/import and archive verification appropriate to long-term ownership. | A defined portable export/import path and metadata/blob verification exercise are specified before claiming archival completeness. |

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

## Policy semantics to decide explicitly

Capture, download, transformation, retention, and external-processing permission are separate decisions. The proposed hierarchy is workspace defaults, account overrides, chat overrides, and explicitly ordered conditional rules. Wayfinder must settle precedence, tie-breaking, missing/unknown sender behavior, and whether exceptions override or restrict inherited policy.

An example requirement is: selected chats keep all text and media metadata, download photos and voice notes, produce smaller versions of large videos, transcribe voice notes through an allowed provider, and optionally retire originals after a verified derivative and a grace period. This example is not the shipped default. The user's earlier preference remains all media for explicitly selected chats.

Newly discovered chats should be reviewable before automatic inclusion unless an explicit dynamic selector authorizes them. Telegram chat folders are an optional selector, not a required workaround for missing browser selection.

## Limitations the product must communicate

- Only accessible Telegram data can be captured. Earlier edits, deletions, expired media, or messages missed during access loss may be unrecoverable.
- Telegram session persistence and application-user authentication are separate lifecycles.
- Secret-chat support requires a separate capability decision; it is not implicitly covered by ordinary cloud-chat archiving.
- Reduced-quality derivatives are not lossless originals. Retention choices must make that visible.
- Live UI delivery begins after source receipt and database commit. Historical downloads and external processing can take longer.
- Local browser access still requires a defined authentication/origin policy; loopback binding is not a substitute for that design.

## Boundaries and open decisions

The initial product is an archive and reader with administration. Sending Telegram messages, joining chats automatically, a desktop shell, pixel-perfect Telegram cloning, billing, Kubernetes operators, and custom codec/storage engines are outside the proposed first release.

Wayfinder must decide supported native OS/CPU targets; release milestones and quantitative scale/latency goals; license and upstream-code reuse; Telegram library and app-registration provisioning; isolation and identity/auth model; metadata/search backends; encryption/key recovery; policy precedence; edit/delete retention; transcoder profiles/hardware support; provider priorities; import scope; MCP permissions/authentication; and operational backup/restore objectives.

See [architecture](architecture.md) for candidate answers and decision questions. The earlier two-port addon idea is historical context, not a requirement for this replacement to expose two ports or retain the old app.
