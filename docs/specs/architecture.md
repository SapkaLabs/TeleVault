# Architecture proposal and decision frontier

Status: candidate design based on the accepted direction, not a set of locked ADRs. Requirement IDs refer to the [baseline](baseline.md).

Delivery priority: the user confirmed a Windows-tested MVP, packaged as a portable executable folder whose launch starts the backend and opens the browser. The first workflow is one local owner/workspace with multiple Telegram accounts, browser login and named chat selection, local text/all-media capture, live viewing, pause/resume and restart recovery. Other platforms, Docker/server operation, larger-scale validation, MCP, transcoding, external transcription, advanced rules, remote storage and multi-user administration remain later planning concerns. Preserve the workspace/account/session and durable-state foundations; full distributed/provider implementations are not prerequisites to the MVP. See the [MVP sequencing clarification](baseline.md#mvp-sequencing-clarification-2026-11-12). Technology and security mechanisms remain decisions.

## Deployment and module structure

Use a Rust workspace with deep modules and selectable process roles. One native command can run the modules together; a server deployment can place archive and media workers in separate containers. A compiled browser frontend is served by the core, so Node.js is a build dependency rather than an end-user runtime.

| Module | Responsibility and small external interface |
|---|---|
| Identity and access | Resolve an authenticated principal, workspace membership, and authorized operations; enforce them for every entry point. |
| Account management | Begin/advance/cancel Telegram login, discover chats, pause/reconnect/revoke accounts; own encrypted session persistence and connection leases. |
| Policy | Validate and preview a versioned policy; evaluate an item and return a decision with reasons. Keep evaluation pure. |
| Archive | Commit normalized messages, observed revisions, relationships, and source positions; query authorized archive views. |
| Jobs | Enqueue, lease, retry, cancel, and complete durable work with stable logical identity and attempt history. |
| Blob storage | Stage, verify, publish, read ranges, relocate, and retire authorized objects; hide local/remote storage differences. |
| Media processing | Probe and transform a source under a versioned profile; verify and publish a derivative. |
| Content connectors | Submit/cancel/query a provider job; authenticate callbacks and normalize results with provenance. |
| Delivery | Expose HTTP, browser updates, and MCP as adapters to shared application operations. |

These are logical ownership boundaries, not a requirement for nine independently deployed services. Avoid introducing a distributed RPC hop where a Rust call suffices. A small installation must not require an orchestrator or a message broker.

Candidate roles: `serve` (all local modules), `core`, `archive-worker`, `media-worker`, and `mcp-stdio` (a local adapter to the running application). Exact CLI names remain provisional. A Docker deployment uses persistent metadata/blob volumes and private internal connectivity; the core does not need the Docker socket to apply configuration.

## Technology candidates and evidence

- Tokio/Axum for async execution and HTTP: [official Axum docs](https://docs.rs/axum/latest/axum/).
- Selected Windows MVP direction: Grammers, subject to protected-session, login, recovery and media evidence; reconsider TDLib via FFI if a required gate fails. The [Telegram contract](windows-mvp-telegram.md) specifies owner-provided application registration, code/2FA-first login and scoped session ownership. The owner accepted stock Grammers for Windows after the [public-interface experiment](https://github.com/SapkaLabs/TeleVault/issues/24). The archive commits whole batches with their restart positions and reports uncertain coverage even during live capture. [Grammers API](https://docs.rs/grammers-client/latest/grammers_client/), [upstream migration notice](https://github.com/Lonami/grammers), [TDLib](https://core.telegram.org/tdlib/docs/).
- Selected Windows MVP: SQLite with FTS5 for authoritative metadata and basic search, plus managed local media files in a private selectable data directory. The [local storage contract](windows-mvp-storage.md) defines derived publication/recovery rules; the concrete Rust access package/build still needs implementation evidence. [SQLx](https://docs.rs/sqlx/latest/sqlx/) remains a toolkit candidate, not a selected lockfile.
- PostgreSQL and concrete S3-compatible targets remain later planning. [`object_store`](https://docs.rs/object_store/latest/object_store/) and [OpenDAL](https://opendal.apache.org/) are future adapter alternatives; neither is required for the local MVP. Separate migrations, backend contract tests and actual range/multipart/checksum/conditional-write evidence are needed before supporting those deployments; no portable-SQL or shared network SQLite guarantee is made.
- React with a generated/checked HTTP contract for the browser; framework and state management choices should follow the actual interaction needs.
- FFmpeg/ffprobe subprocesses for codecs, packaged with a Rust job supervisor: [official docs](https://ffmpeg.org/ffmpeg.html). Codec availability, licenses, hardware access, and browser playback depend on the selected build and hosts.
- Official Rust [`rmcp`](https://github.com/modelcontextprotocol/rust-sdk) for stdio and Streamable HTTP. Remote authentication and transport-version compatibility need a concrete contract.

## Data and consistency

Use explicit workspace ownership and account-relative source observations. Suggested conceptual records: workspace, membership, Telegram account, peer/chat observation, message, message revision, media reference, blob, derivative, policy revision, policy decision, job/attempt, account lease, committed event, and audit event.

The user requires full captured change history for messages and media, including source deletions. Append distinct message observations and media revisions; derive current query/search views without overwriting the history. Retain already captured media bytes while historical references need them. Separate observation time, source-provided times and source ordering; replay of the same transition must not create a false edit, and a later return to earlier content must not be collapsed by content hash. This uses the selected SQLite archive and the [decided archive identity/projection contract](windows-mvp-archive.md); actual client ordering evidence remains an explicit feasibility gate. Archive observations are distinct from browser-delivery/outbox records and need not have the same lifetime.

Selected MVP archive semantics use separate account archives and scoped workspace/account/peer-kind/peer/message identities. Visible source-deletion markers retain history, and verified accessible non-conflicting migrations link predecessor/successor histories without rewriting source keys. The [archive contract](windows-mvp-archive.md) defines observation provenance, duplicate/ambiguity handling, live/backfill ordering and generation-fenced checkpoints; actual client feasibility remains separately gated.

Commit archive updates, required work and event/outbox intent atomically under the [durable jobs/events contract](windows-mvp-jobs-events.md). SQLite logical jobs and fenced attempts support automatic bounded retries, condition waits and visible Needs attention outcomes. Process delivery at least once and make archive mutations and job completion duplicate-safe. Persist source checkpoints only with durable changes; no end-to-end exactly-once claim.

Blob storage and a database do not share a transaction. Use staging, content verification, durable references, and explicit publication state. Unreferenced uploads require delayed cleanup; garbage collection must account for revisions, derivatives, exports, and active jobs. Tenant-scoped deduplication is the conservative candidate; global deduplication needs a separate isolation and information-leak analysis.

Account leases require a monotonically changing ownership generation checked on writes and job results. Losing ownership must stop the old worker; timeout alone cannot prevent stale writes. Every running job also records its policy revision and applicable cancellation semantics.

## Live configuration and browser delivery

The [main-interface clarification](baseline.md#main-interface-clarification-2026-11-17) makes a familiar Telegram Web-like reader the user-selected direction. The [selected UI specification](windows-mvp-ui.md), decided under the user's delegation and informed by [UI research](../research/telegram-style-ui.md), uses account-scoped chat/conversation navigation, optional history/details, discovery, capture status and sectioned settings. Its interface obligations cover scoped paginated reads, revision-checked configuration, coverage/media state and reading-context recovery. Distinguish Telegram application registration, per-account authorization and later integration credentials. Preserve the accepted account isolation, captured-history and live-policy contracts in every view; actual UI/runtime evidence remains required.

Store operational settings in the database. Environment variables/bootstrap files provide listen addresses, database location, and secret-provider bootstrap. Configuration updates validate and save a new revision with optimistic concurrency, then notify workers. Workers reconcile persisted desired state, so a lost notification cannot leave them permanently stale. UI distinguishes saved, applying, applied, and rejected/failed state.

Use authenticated fetch-based SSE and HTTP commands with the tab-memory bearer selected by the [browser protocol decision](https://github.com/SapkaLabs/TeleVault/issues/20). The [jobs/events contract](windows-mvp-jobs-events.md) supplies durable replay/resync semantics; the [local access specification](local-access.md) supplies owner-only launch/handoff, media credential bridging, expiry/reopen behavior and unrun release gates. Open subscriptions only after authentication and close on revocation; do not weaken security for a convenient stream API. Actual Rust/browser/storage integration remains to be validated.

Events have workspace-scoped cursors with an archive/stream epoch and bounded count/age/byte retention. Reconnect replays committed events or explicitly refreshes an authorized snapshot with a consistent high-water mark; pruning notifications never prunes captured observations/media. Slow consumers get bounded buffering and resync. Exact initial defaults and the acceptance matrix are in the [jobs/events contract](windows-mvp-jobs-events.md). Later multi-host wake-ups are hints rather than durable delivery; server database/coordination behavior needs its own staged validation.

## Secure storage and processing

Separate application-user authentication from Telegram authorization. The Windows MVP uses the selected [local access and account-control contract](local-access.md): a legitimate executable launch authorizes the browser, with a loopback-only backend and no separate TeleVault password. Bootstrap/session validation and origin/CSRF protections remain required; the specification does not claim implemented security. Persist Telegram-session secrets under the separately decided protection model; handle OTP/2FA inputs transiently. Server/LAN/TLS deployment, multi-user membership and remote MCP authorization remain later-stage decisions.

Define the threat model before selecting encryption: protection from a stolen disk, storage-provider access, other tenants, and a compromised processing host are different goals. A backend that searches plaintext or transcodes media necessarily accesses decrypted content. Secure full-text indexes and temporary files belong in that model.

Selected Windows MVP policy: current-user Windows DPAPI protects persisted Telegram authorization; metadata/search and media use a private per-user local directory without application-wide archive encryption. After Windows-profile loss or a PC move, recover archive data and reauthorize Telegram. Offline confidentiality depends on verified disk/destination encryption, not merely Windows file permissions. See the [Windows MVP threat model](windows-mvp-threat-model.md); actual SDK persistence and browser/IPC mechanisms still require the specified evidence.

For later server/remote stages, encrypted volumes/database storage, envelope-encrypted blobs and a per-workspace key hierarchy with an external secret/KMS provider remain candidates. Established seekable encryption, rotation, backup key custody and search behavior need their own later decisions; they are not prerequisites to the local MVP. Do not invent cryptography or confuse a lost archive key with a forgotten password.

Workers process untrusted media with bounded CPU/RAM/time/temp space, controlled subprocess arguments, restricted filesystem access and minimal network access. Provider jobs use scoped credentials, explicit content-egress permission, cost limits, request/attempt identity, and authenticated replay-resistant callbacks. Callback identity is tied to a stored job/workspace, not trusted from a content hash in the body. Configured endpoints require a deliberate local-network/remote-network access policy.

MCP tools use the same authorization and policy operations as HTTP. Candidate read tools: list accounts/chats, search messages, get conversation/transcript, inspect status. Candidate write tools: preview/apply policy, pause/resume, request processing. Scope read and admin access separately; treat archived content as untrusted data, not agent instructions. Secrets are never MCP resources.

## Media and storage lifecycle

Retain permitted metadata even when bytes are filtered or postponed. Model discovered, filtered, queued, downloading, verified, processing, available, retryable failure, source unavailable, and intentionally retired distinctly; settle the exact state machines before implementation.

Keep originals and derivatives separate. A transform profile records codec/container, quality/size targets, resolution/frame-rate constraints, audio handling, tool version, and hardware capability requirements. Verify output and actual savings before optionally retiring an original under explicit retention policy. Avoid repeatedly encoding a derivative as if it were an original.

Provide disk quotas/free-space thresholds, temporary-space reservations, per-tenant fairness, account-level Telegram backoff, and live-capture priority over backfill. Storage migration is a resumable copy/verify/cutover operation; replicated objects still require a backup strategy. Backup metadata, blobs, and recoverable keys with a consistent manifest and an exercised restore.

## Decisions for Wayfinder

| Key | Decision question | Depends on |
|---|---|---|
| D01 | What is the release destination: platform/CPU matrix, users/accounts/data scale, latency and recovery targets? | Existing user requirements |
| D02 | Original TeleVault code/documentation use MIT with independent implementation; no upstream GPL source/test adaptation. Exact dependency and later FFmpeg packaging remain component-specific decisions. | [Licensing decision](https://github.com/SapkaLabs/TeleVault/issues/6); reference inventory |
| D03 | Does current Grammers meet login, updates, recovery and downloads needs, or is TDLib justified? | D01, D02 |
| D04 | Local MVP access and account-control behavior are selected; [the local access contract](local-access.md) records the boundary. Multi-user membership and MCP grants are deferred. | [Access decision](https://github.com/SapkaLabs/TeleVault/issues/7); D01 |
| D05 | MVP: Windows user-scoped protection for authorization, private archive directory without whole-archive application encryption, and fresh Telegram login after profile loss/new PC. Concrete browser handoff and later remote/key models remain separate follow-ups. | [Security decision](https://github.com/SapkaLabs/TeleVault/issues/8); [MVP threat model](windows-mvp-threat-model.md) |
| D06 | MVP: SQLite/FTS5 and managed local media files in a private, selectable local data directory. The [storage contract](windows-mvp-storage.md) defines local correctness requirements; server/remote backends remain a later decision. | [Storage decision](https://github.com/SapkaLabs/TeleVault/issues/11); D01, D05 |
| D07 | MVP: explicit per-account chat selection, all-media/live-plus-backfill capture, live deselection/pause and retained append-only message/media history. [MVP policy](windows-mvp-policy.md) defines the local contract; advanced precedence/retention remains later. | [Policy decision](https://github.com/SapkaLabs/TeleVault/issues/10); baseline journeys; D04 |
| D08 | Which archive identity/revision/checkpoint and lease contracts prevent cross-account errors and stale writes? | D03, D04, D06 |
| D09 | What durable job and event contracts support crash recovery, browser replay, and fairness? | D06, D08 |
| D10 | Which transcode presets and provider contracts are needed first, with what egress permissions and budgets? | D01, D02, D05, D07 |
| D11 | What export/import, verification and backup/restore guarantees define archive ownership? | D05, D06, D08 |
| D12 | What coherent first release and incremental milestones demonstrate all mandatory requirements? | D01–D11, with further questions surfaced as needed |

These are seed questions, not published issues or predetermined answers. Some require live human preference; others require research or a focused prototype. Keep visual polish secondary to login, discovery, policy application, tenant isolation, and recovery. Do not reopen an explicit user requirement merely because implementation is difficult.
