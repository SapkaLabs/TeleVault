# Architecture proposal and decision frontier

The owner selected C# and .NET 11 for the rewrite. The first deliverable is a framework-dependent Windows 11 desktop application with the existing browser reader, capture behavior and development diagnostics. The Rust executable at [f108a00](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b) supplies the parity reference. The following host and provider interfaces are engineering decisions derived from that scope. [Product baseline](baseline.md) · [Decision record](../adr/0003-dotnet-worker-hosts.md)

## Hosts and administration

The archive worker owns Telegram connections, backfill, jobs, publication, queries and the authenticated browser API. Both hosts compose the same application modules. The worker and its contracts target platform-neutral .NET 11. Windows controls, tray, singleton handoff, OS end-session handling and owner-specific secret protection live behind host interfaces. Keep the existing React reader and its versioned HTTP, events and media contracts. Browser account controls operate on the same worker that captures the data.

| Deployment | Owner and lifecycle | Administration |
| --- | --- | --- |
| Windows 11 desktop MVP | One resident GUI per owner starts one worker in process. The GUI can drain and create a fresh worker while retaining its own identity and diagnostic session. | Native Settings controls archive moves and logging. The existing web interface owns accounts, policy and reading. Confirmed Stop takes the API, reader, capture and jobs offline. The native window can start them again. |
| Headless service, later | A service manager starts the same worker without a display, tray, browser launch or Windows-specific UI dependencies. Termination signals invoke the same drain path. An OS supervisor owns process boot and recovery. | Serve the same web admin panel and reader. Authenticated admins can inspect health, administer accounts and control archive work. A fully exited host is started by its supervisor. Remote access, transport security and service-account secret storage require their own qualification. |

Use a .NET Generic Host for shared startup, cancellation and shutdown, ASP.NET Core for the existing API, and WinForms as the proposed first desktop host. Keep the modules together on the desktop. Introduce a process boundary only when a deployment needs independent ownership or scaling. [Generic Host](https://learn.microsoft.com/en-us/dotnet/core/extensions/generic-host) · [Module contracts](module-interfaces.md) · [Desktop lifecycle](desktop-lifecycle.md)

## Development build

Build with the installed .NET 11 SDK. Record the exact SDK and shared framework versions tested. Publish framework-dependent Windows x64 output with the existing reader assets, icon, required application libraries and native SQLite dependency. The desktop supplies the matching .NET 11 Windows Desktop and ASP.NET Core shared frameworks. Document how to identify and remedy a missing runtime. Do not ship a standalone runtime bundle for development. The setup-local-sdk workflow permits an isolated SDK for a developer who needs a compatible SDK after checking the host. SDK resolution and installed application runtimes are separate checks. [Framework-dependent publishing](https://learn.microsoft.com/en-us/dotnet/core/deploying/)

## Metadata and binary storage

Configure the metadata provider and media store independently. Metadata owns scoped messages, history, search, policy, work, references and checkpoints. The media store owns staged and verified bytes, stable object keys and authorized range reads. Store provider identity and object keys in metadata. Resolve filesystem paths or service endpoints in the storage adapter. Keep credential references outside persisted media identifiers.

| Installation | Metadata writer | Media store | Qualification |
| --- | --- | --- | --- |
| Small Windows installation | SQLite with FTS5, one archive writer, local private disk | Managed local files beside the database by default | Required for MVP. Exercise offline move, restart, full disk and missing volume. |
| Large or server installation | PostgreSQL with provider-specific migrations, transactions and indexed search | Independently configured durable object storage. S3-compatible storage is a candidate. | Later. Exercise worker, database and media store in separate containers with distinct credentials, endpoints and persistence. Test each dependency failing while the other remains healthy. |

Expose archive operations such as commit an admitted batch, claim work, publish a verified media reference and read a scoped snapshot. Keep SQL and backend-specific search inside each provider. Run the same behavioral contract suite against each supported engine, including ordering, idempotence, search visibility, lease fencing and migration. Provider configuration must permit independent database and media endpoints without assuming a shared filesystem or cross-store transaction. The MVP ships and tests the SQLite and local-file adapters. PostgreSQL and remote media adapters are later implementation commitments.

Stage bytes under a unique key, verify length and checksum, then publish the reference in a guarded database transaction. An interrupted upload stays incomplete. A successful upload followed by a database outage leaves a recoverable unreferenced object. Retry verifies object identity before reuse. Never infer deletion from an unavailable endpoint. Exercise restarts at both failure points. Qualify backup and restore of a consistent metadata snapshot with its referenced blobs.

## Technology choices requiring evidence

WTelegramClient is a candidate for managed Telegram access. Qualify code/2FA, Windows-protected session persistence, checkpoint control, history, media renewal and restart gaps before committing to it. The logging provider must meet the [retention and privacy contract](windows-diagnostic-logging.md). Pin the actual packages, native dependencies and licenses in the implementation evidence. Prior Rust and Java experiments are comparative evidence only.

## Data and consistency

Use explicit workspace ownership and account-relative source observations. Suggested conceptual records: workspace, membership, Telegram account, peer/chat observation, message, message revision, media reference, blob, derivative, policy revision, policy decision, job/attempt, account lease, committed event, and audit event.

The user requires full captured change history for messages and media, including source deletions. Append distinct message observations and media revisions; derive current query/search views without overwriting the history. Retain already captured media bytes while historical references need them. Separate observation time, source-provided times and source ordering; replay of the same transition must not create a false edit, and a later return to earlier content must not be collapsed by content hash. This uses the selected SQLite archive and the [decided archive identity/projection contract](windows-mvp-archive.md); the [Grammers experiment](https://github.com/SapkaLabs/TeleVault/issues/24) supplies bounded ordering evidence. Archive observations are distinct from browser-delivery/outbox records and need not have the same lifetime.

Selected MVP archive semantics use separate account archives and scoped workspace/account/peer-kind/peer/message identities. Visible source-deletion markers retain history, and verified accessible non-conflicting migrations link predecessor/successor histories without rewriting source keys. The [archive contract](windows-mvp-archive.md) defines observation provenance, duplicate/ambiguity handling, live/backfill ordering and generation-fenced checkpoints; live interoperability and packaged recovery remain release checks.

Commit archive updates, required work and event/outbox intent atomically under the [durable jobs/events contract](windows-mvp-jobs-events.md). SQLite logical jobs and fenced attempts support automatic bounded retries, condition waits and visible Needs attention outcomes. Process delivery at least once and make archive mutations and job completion duplicate-safe. Persist source checkpoints only with durable changes; no end-to-end exactly-once claim.

Blob storage and a database do not share a transaction. Use staging, content verification, durable references, and explicit publication state. Unreferenced uploads require delayed cleanup; garbage collection must account for revisions, derivatives, exports, and active jobs. Tenant-scoped deduplication is the conservative candidate; global deduplication needs a separate isolation and information-leak analysis.

Account leases require a monotonically changing ownership generation checked on writes and job results. Losing ownership must stop the old worker; timeout alone cannot prevent stale writes. Every running job also records its policy revision and applicable cancellation semantics.

## Live configuration and browser delivery

The [main-interface clarification](baseline.md#main-interface-clarification-2026-11-17) makes a familiar Telegram Web-like reader the user-selected direction. The [selected UI specification](windows-mvp-ui.md), decided under the user's delegation and informed by [UI research](https://github.com/SapkaLabs/TeleVault/blob/19b3c716ca596e1f7e88d2ece11257bfb565fb49/docs/research/telegram-style-ui.md), uses account-scoped chat/conversation navigation, optional history/details, discovery, capture status and sectioned settings. Its interface obligations cover scoped paginated reads, revision-checked configuration, coverage/media state and reading-context recovery. Distinguish Telegram application registration, per-account authorization and later integration credentials. Preserve the accepted account isolation, captured-history and live-policy contracts in every view; actual UI/runtime evidence remains required.

Store operational settings in the database. Environment variables/bootstrap files provide listen addresses, database location, and secret-provider bootstrap. Configuration updates validate and save a new revision with optimistic concurrency, then notify workers. Workers reconcile persisted desired state, so a lost notification cannot leave them permanently stale. UI distinguishes saved, applying, applied, and rejected/failed state.

Use authenticated fetch-based SSE and HTTP commands with the tab-memory bearer selected by the [browser protocol decision](https://github.com/SapkaLabs/TeleVault/issues/20). The [jobs/events contract](windows-mvp-jobs-events.md) supplies durable replay/resync semantics; the [local access specification](local-access.md) supplies owner-only launch/handoff, media credential bridging, expiry/reopen behavior and browser release gates. Open subscriptions only after authentication and close on revocation; do not weaken security for a convenient stream API. The Windows access and packaged-reader records are linked in the [implementation status](baseline.md#windows-implementation-status).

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

After the MVP, allow an explicit policy to compress selected media already stored in the archive. Process the retained original as a durable job, record the source revision, profile and encoder version, verify playability, integrity and actual savings, then publish the derivative. Keep the original on failure or insufficient savings. Any later retirement of an original requires a separate explicit retention policy. [Media decision](https://github.com/SapkaLabs/TeleVault/issues/14)

Provide disk quotas/free-space thresholds, temporary-space reservations, per-tenant fairness, account-level Telegram backoff, and live-capture priority over backfill. Storage migration is a resumable copy/verify/cutover operation; replicated objects still require a backup strategy. Backup metadata, blobs, and recoverable keys with a consistent manifest and an exercised restore.

## Decisions for Wayfinder

| Key | Decision question | Depends on |
|---|---|---|
| D01 | What is the release destination: platform/CPU matrix, users/accounts/data scale, latency and recovery targets? | Existing user requirements |
| D02 | Original TeleVault code/documentation use MIT with independent implementation; no upstream GPL source/test adaptation. Exact dependency and later FFmpeg packaging remain component-specific decisions. | [Licensing decision](https://github.com/SapkaLabs/TeleVault/issues/6); reference inventory |
| D03 | Which .NET Telegram adapter meets the protected-session, durable checkpoint and media recovery contract? | Windows parity |
| D04 | Local MVP access and account-control behavior are selected; [the local access contract](local-access.md) records the boundary. Multi-user membership and MCP grants are deferred. | [Access decision](https://github.com/SapkaLabs/TeleVault/issues/7); D01 |
| D05 | MVP: Windows user-scoped protection for authorization, private archive directory without whole-archive application encryption, and fresh Telegram login after profile loss/new PC. Concrete browser handoff and later remote/key models remain separate follow-ups. | [Security decision](https://github.com/SapkaLabs/TeleVault/issues/8); [MVP threat model](windows-mvp-threat-model.md) |
| D06 | SQLite and local files serve small installations. PostgreSQL and separately deployable media storage serve larger installations. Which remote provider passes conformance? | Later server qualification |
| D07 | MVP: explicit per-account chat selection, all-media/live-plus-backfill capture, live deselection/pause and retained append-only message/media history. [MVP policy](windows-mvp-policy.md) defines the local contract; advanced precedence/retention remains later. | [Policy decision](https://github.com/SapkaLabs/TeleVault/issues/10); baseline journeys; D04 |
| D08 | Which archive identity/revision/checkpoint and lease contracts prevent cross-account errors and stale writes? | D03, D04, D06 |
| D09 | What durable job and event contracts support crash recovery, browser replay, and fairness? | D06, D08 |
| D10 | Which transcode presets and provider contracts are needed first, with what egress permissions and budgets? | D01, D02, D05, D07 |
| D11 | What export/import, verification and backup/restore guarantees define archive ownership? | D05, D06, D08 |
| D12 | What coherent first release and incremental milestones demonstrate all mandatory requirements? | D01–D11, with further questions surfaced as needed |

These are seed questions, not published issues or predetermined answers. Some require live human preference; others require research or a focused prototype. Keep visual polish secondary to login, discovery, policy application, tenant isolation, and recovery. Do not reopen an explicit user requirement merely because implementation is difficult.
