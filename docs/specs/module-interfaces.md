# Module interfaces and deployment roles

The current desktop uses the [local administrator](local-access.md), [single data directory](windows-mvp-storage.md#data-location-and-ownership) and [Serilog diagnostics](windows-diagnostic-logging.md). Earlier interface descriptions for launcher approval, profile locators, archive moves and CLI log controls describe the previous desktop.

Use the [project reference directions](architecture.md#projects-and-reference-direction) with the interfaces below. Names describe the operations and their invariants. Part 2 preserves existing HTTP contracts and worker behavior while moving callers to these interfaces. Part 3 changes the schema and provider implementation. Part 4 qualifies the native host and OS adapters. [Final evidence](../planning/staged-delivery.md#final-overhaul-qualification)

## Authority and operation coverage

A **principal** carries an application user identity, one workspace, effective Telegram account grants, effective operations, grant/membership revisions and expiry where applicable. Only Access constructs one from verified sign-in evidence plus the current membership. The local launch grant and a later sign-in method resolve the same type. An authenticated application user may select any workspace in which they have active membership. Resolve a new workspace principal before switching, under the Owner, Operator or Reader role and explicit account grants. See the [access decision](../adr/0010-application-users-and-client-grants.md). Workspace-wide administrative authority is a separate operation grant with an explicit workspace target. Principal values and trusted worker authority are created inside the process, never parsed from an HTTP request.

Every application operation takes a principal first. Validate the operation, requested scope and grant freshness before reading or admitting work. The Data module takes the same principal for protected operations and scopes all queries and mutations by the workspace and allowed Telegram accounts. It checks current authorization and target fences in the final write transaction. Ordinary reads use a consistent scoped snapshot and repeat authorization before releasing a page, opening a range, writing a bounded block or sending an event. Order grant revocation with command admission and outbound admission, and cancel active delivery. Foreign and missing IDs have the same scoped lookup outcome. Signature-level permission failures may be explicit regardless of whether a resource exists.

Scheduled source/work actions use Access-resolved internal principals for reserved application identities, each limited to one current account or job and its allowed operations. They carry no browser grant. At admission save the initiating user's audit identity and any authorization that must be revalidated during execution. Continuing capture under durable approved configuration uses the account runtime authority. Commands still pending user authorization fail after its revocation. Callback authority, when introduced, is limited to the stored provider, workspace, account, attempt and revision. Worker identity, account generation and job attempt are separate checks.

Before authentication, only bootstrap exchange, safe setup/error responses and public compiled assets are accessible from the transport. Local launch authenticates the OS owner and issues instance-bound evidence for the configured local user. Access initializes the first local owner and workspace together when creating a fresh archive. Subsequent starts resolve the existing binding without granting ownership over imported or restored data. Access privately resolves verified subjects and current membership for admission. Browser DTOs, unverified workspace selectors and internal work records cannot mint principal values.

Part 2 inventories actual operations, including:

| Surface | Operation families to exercise |
| --- | --- |
| Access | Bootstrap/exchange, revoke, resolve active access. Exercise foundation membership/role and scoped-grant operations when delivered. |
| Telegram and policy | Registration status/update, account list/create, login start/advance/cancel/status, discovery, selection read/save, status, pause/resume, disconnect and revocation/verification retry. |
| Archive and work | Admit live batch/history page, apply control and policy revisions, enqueue/claim/renew, record progress/wait/failure, retry/recheck, publish verified media and verify recovery. |
| Reader | Archive/status/roster pages, timeline/anchor, history, retained observation, shared media, search/count/snippet, reading preferences, authorized ranges, work snapshots and replay. |
| Host | Owner start/stop, local browser launch, archive root selection/move/recovery, diagnostics level read/write. |

Use two synthetic workspaces with overlapping account, chat and message identifiers. For every application operation test both foreign and nonexistent targets with the same response, and exercise revoked/stale authorization at admission. Where a local lifecycle operation is performed before the worker runs, the platform authenticates the owning OS identity and the host checks installation-scoped authority. It has no archive-content access. [Threat-model verification](windows-mvp-threat-model.md#7-verification-and-review)

## Modules

The figures below are inherited implementation settings or engineering limits to verify and tune. They carry no service-level commitment. Every module has a finite admission limit. Use explicit per-installation limits when there is no established numeric default and reject overflow with a recoverable outcome. Network I/O, file/IPC operations, subprocesses and transport waits run outside database transactions. Database-engine I/O is part of executing a database transaction.

### Contracts

- **Interface** Validated values for application user, workspace, Telegram account, peer kind and source ID, message/observation/media revision, job/attempt, generation, policy revision and cursor. Validate storage/transport input before constructing semantic values. Preserve opaque string wire IDs and reject unsupported variants or versions.
- **Authority** Pure value parsing grants no authority. The Access factory is the trusted construction path for principal values. A typed ID identifies a target and must still pass the operation's scope checks.
- **Secrets** No secret reads. Sensitive inputs use explicitly redacted request types that do not stringify their contents.
- **Bounds** Each parser enforces field and envelope limits set by its caller. No queue or archive collection lives here.
- **Transaction** No I/O. Pure validation can run before an operation opens a transaction or against values it reads inside one.

### Access

- **Interface** `ResolvePrincipal(signInEvidence, workspace)`, `Require(principal, operation, target)`, `ResolveInternalPrincipal(workAuthority)`, `ChangeMembership`, `ChangeGrant` and `Revoke`. The sign-in seam validates local launch evidence first. Later OpenID Connect maps a verified issuer and subject to the same application user and principal. Include security audit with membership/privilege mutations.
- **Authority** Verify sign-in evidence, resolve active membership and intersect role, resource and client grants. Check the actor's grant-management operation and target workspace before changing permissions. Protect against stale edits and self-escalation. Only the worker composition can supply internal authority evidence. A revoked principal cannot admit a new command or protected delivery.
- **Secrets** Short-lived launch evidence, tab session credentials and verification material for a configured sign-in method. No Telegram sessions, OTP/2FA persistence or archive content. Store external-provider credentials via protected references when delivered.
- **Bounds** Keep no more than the MVP's 32 pending desktop bootstraps and 64 in-process browser grants by default. Expire/evict them predictably. Page membership/grant lookups or use a bounded scoped lookup with a limit, rejecting over-limit grants without broadening access. Bound active revocation listeners through Delivery admission limits.
- **Transaction** Read current membership/grant facts and commit a change, new version and audit event atomically through Data. Verify external identity evidence and signal cancellation after authoritative admission/revocation is recorded, outside the transaction.

### Accounts and Capture

- **Interface** Read/connect accounts, configure registration, begin/advance/cancel login, discover accessible chats, pause/resume/disconnect/retry, verify identity, and supervise live batches, backfill and reconciliation. The scope includes a workspace and Telegram account. Maintain exactly one live runtime per connected account, with its session, backoff, pause state, durable checkpoint and ownership generation.
- **Authority** Human calls require the matching account or workspace operation at entry and stage/commit admission. A login response must match the current attempt and verified Telegram identity. Data enforces a unique active binding at activation and returns a scope-safe conflict without disclosing another workspace. Loss of the binding never changes historical ownership. Runtime intake uses Access-issued account authority, checked on every capture commit against current generation, account controls and policy revision.
- **Secrets** Scoped registration, Telegram code/2FA input in memory while processing, and the account's mounted authorization via Telegram. Reply with challenge/status only.
- **Bounds** One active runtime and at most one pending login/control operation per account. Use explicit connection, input byte/batch and backlog limits. Keep a bounded live input batch and apply stop/recover-from-durable-position backpressure. Page discovery and history with the selected adapter's bounds. Account-local waits release shared capacity.
- **Transaction** Perform all source login, reconnect, discovery, live/history reads and revocation outside transactions. Admit a complete capture batch, its jobs, notifications and restart position in one Data transaction. Protection-store I/O happens before the metadata reference transaction.

### Telegram

- **Interface** WTelegramClient transport for begin/advance/verify/revoke, scoped discovery, live/history receive, read original chunks and refresh a reference for the same revision. Offer normalized envelopes and durable checkpoint candidates. Keep SDK shapes inside the module. The existing scripted client and concrete WTelegramClient exercise the source-client seam.
- **Authority** Accounts and Capture admits the user's command and supplies the scoped internal account principal or login attempt. Telegram checks the active runtime/attempt, bound secret identity and expected source/account when mounting, reading or revoking. Resume only against verified identity and committed position.
- **Secrets** Scoped Telegram application registration, active session payload, transient login inputs and source access metadata. Use the platform protector for every durable authorization path.
- **Bounds** No unbounded stream or per-message task creation. Request 64-entry history and discovery pages. Commit the complete returned discovery page, including rows above the requested count. Use bounded source batches, the supported media chunk size and the existing protected byte and position limits. One mounted client per runtime.
- **Transaction** No Telegram network or protection-store calls inside a database transaction. Return candidate checkpoints to Data through Accounts and Capture after receiving.

### Capture Policy

- **Interface** `ReadSelection`, `SaveSelection(expectedRevision, edits)`, `EvaluateCapture(scope, facts, revision)` and `AcknowledgeApplied`. Evaluate existing chat selection as a pure scoped decision. Future workspace/account/chat rules, preview and re-evaluation extend this module.
- **Authority** Require policy read/write on the workspace/account/chat as appropriate. Account runtime evaluation uses the scoped runtime principal. Save checks expected revision and authority again at commit. For a stale revision return a conflict and authorized current state.
- **Secrets** No credentials or sessions. Only scoped selection, capture facts and revisions.
- **Bounds** Page selection/discovery, bound the edits per command and use one bounded policy snapshot per active runtime. Durable selection/re-evaluation work replaces in-memory queues. Preview and re-evaluation later use capped pages/scan budgets.
- **Transaction** Pure evaluation and affected storage changes may be composed into a short database transaction. Save desired revision, affected eligibility and notification together. Signal or perform account work after commit.

### Data and provider

- **Interface** `AdmitBatch`, `AdmitHistoryPage`, `ClaimWork`, `RenewClaim`, `RecordWorkOutcome`, `PublishVerifiedMedia`, `ReadScopedSnapshot`, `SearchScoped`, `ReadReplay`, `StageMedia` and scoped account, policy, access and recovery operations. An admitted live batch commits deduplicated observations, checkpoint, jobs and browser notifications together. A provider adapter implements migrations, connection/search/concurrency mechanics. No EF or provider query surface crosses into application callers.
- **Authority** Accept an Access-resolved principal and validated scope, then constrain every query, join, update and projection to it. Check current principal revision, policy/control revision, generation and current unexpired job attempt as applicable in the write transaction. The only pre-principal lookup is Access's private resolution of a verified sign-in subject and requested membership. Persist no browser token in work records.
- **Secrets** Read protected secret references, never their plaintext values. The provider may read only its own connection secret when a later deployment requires one.
- **Bounds** Separate bounded writer admission from paged reads. SQLite has one writer per archive identity. Use bounded batches, indexed predicates, keyset pages, explicit query/write budgets and short context lifetimes. Apply backpressure by refusing or deferring admission. Never materialize an archive or a work backlog.
- **Transaction** Require one short database transaction per atomic operation or view snapshot. Includes database changes and its notification, authorization audit or scoped projection when applicable. File staging, protected-store changes, network calls, wakeups and retry waits occur outside it. A failed migration leaves a usable archive.

### Work

- **Interface** `ClaimEligibleWork`, `Renew`, `ReportProgress`, `Wait`, `Retry`, `Complete` and `Cancel`. Logical jobs receive fresh fenced attempts. Recover pending claims and durable waits after interruption. Retries for unknown external outcomes reconcile first.
- **Authority** User retry/recheck/cancel checks work-specific permission and scoped job identity. Scheduler gets an Access-resolved work principal bound to account, immutable target and current attempt. Recheck scope, generation, policy and state before side effects/admission and again at publication. A stale attempt cannot renew or attach.
- **Secrets** No session or processor credential exposure. Dispatch typed references to the narrow handler that needs them.
- **Bounds** By default scan at most 100 jobs. Run two active bulk quanta globally, one per account and one backfill globally. Yield at bounded chunk/page boundaries. Prioritize live intake and fairly rotate eligible work. Persist queue and retry budgets. Use [durable work defaults](windows-mvp-jobs-events.md#scheduling-storage-pressure-and-restart).
- **Transaction** Claim/renew/state transitions and committed outcomes use Data operations. Downloads, storage checks, retry waits, handler processing and cancellation signals occur outside transactions.

### Media

- **Interface** `StageTransfer`, `VerifyAndPublishObject`, `AttachVerifiedReference`, `OpenAuthorizedRange`, `InspectPressure` and `ReconcileStaging`. Use immutable keys independent of filenames or hashes supplied by a user. Archived active or unknown formats are attachment-only. Future media policy/derivatives extend this same module and preserve historical media references.
- **Authority** Transfer is authorized by Work's current attempt and intended media revision. Reads require Reader authority for the owning reference and ongoing range admission. Data fences attachment after verification. Cleanup requires verified ownership, a healthy store and proof that neither retained references nor active work need the object.
- **Secrets** Read only the scoped file/source reference. Obtain Telegram chunks through Telegram. A later remote adapter can read only its own storage credential. Media bytes are private and never diagnostic fields.
- **Bounds** Stream by supported bounded chunks (MVP maximum 512 KiB per transfer block) and cap active reads/transfers. Reserve disk space for metadata and in-flight work. Grow unknown-size reservations by chunk. Page orphan scans. No universal file-size cutoff for selected accessible originals.
- **Transaction** Stream, flush, verify length/checksum, publish and open files outside the transaction. Commit the scoped verified reference, attempt outcome and browser notification together through Data. Leave tracked recovery intent for partial failure.

### Reader and Replay

- **Interface** `ReadScopedSnapshot`, paged account/roster/timeline/history/retained revision/shared media, `Search`, scoped preferences/settings, `ReadWorkSnapshot`, `OpenMedia` and `ReplayAfter`. A snapshot includes its committed high-water cursor. Return a safe resync if the retained window expired. Views preserve observed order, explicit deletions and unavailable media.
- **Authority** Require the relevant read or preference operation, intersect account selectors, and check references to both the requested resource and any retained media. Recheck principal for page and stream admission. Search counts/snippets use the same filters as result rows. Cursors bind to archive/epoch/workspace/account scope and authorize nothing.
- **Secrets** Authorized archive content only. No access to Telegram authentication, internal secret references or raw client payloads.
- **Bounds** Read one bounded page at a time. Start with the MVP page sizes (48 timeline, 32 history, 24 shared media, 30 search, 100 roster). Truncate/limit wire fields and cap search terms and work; use keyset cursors. No independent unbounded queue.
- **Transaction** Build a view and high-water mark in one bounded read snapshot. Release it before serialization/delivery, waiting for notifications or opening a file range.

### Delivery

- **Interface** Serve compiled reader, bootstrap exchange, scoped versioned HTTP commands/queries, authorized fetch-SSE and range/download transport. Parse distinguishable invalid input, missing/expired grant, denied operation, uniform scoped miss, version conflict, retryable wait and committed or pending outcomes. [Browser protocol](local-access.md)
- **Authority** Validate host/origin/request constraints and resolve the grant through Access. Pass its principal to every operation. Bind the media bridge to its initiating tab and recheck grant state before event or byte release. Browser code supplies no trusted identity or permission.
- **Secrets** Short-lived bootstrap input and tab grant in memory. Redact all credential paths. Qualify the target's one-use credential transport without secrets in URLs, logs, persistent browser storage or fixtures.
- **Bounds** Enforce payload, page, connection, range and write limits. The initial SSE cap is four streams per grant/eight per backend, 256 events or 1 MiB per subscriber, and 15 seconds for a stalled write. Follow the [retention and replay defaults](windows-mvp-jobs-events.md#committed-browser-events).
- **Transaction** No transport reads/writes, socket waits or file I/O in a database transaction. Use module operations and deliver only committed outcomes.

### Platform

- **Interface** Protect/open/remove a typed secret payload, validate/pin private locations, acquire/release an archive writer lease, acquire and authenticate an owner-only local instance/handoff, open the trusted browser, report tray support and end-session signals. Platform returns typed unsupported, denied, busy and unavailable outcomes.
- **Authority** Require the owning OS identity for desktop handoff, private directories and secret operations. Verify peer identity in both directions and bind to the running instance. Validate archive/store identity for writer lease and path operations. Only trusted host composition or scoped operation callers may invoke these interfaces. Platform authentication by itself conveys no archive privilege.
- **Secrets** The protector sees the payload only for the requested purpose/scope. Instance handoff carries a small authenticated command and status, with no Telegram/session payload. The browser launcher receives the owned local origin and a nonsecret navigation identifier.
- **Bounds** One resident desktop instance per OS owner, one active writer per archive identity on a supported SQLite location, capped IPC concurrency/frame size/deadline, and limited secret payloads. Invalid or stale streams close promptly. OS shutdown uses a bounded drain.
- **Transaction** Execute filesystem, IPC, protected storage, default browser and operating-system actions outside database transactions.

### Worker

- **Interface** `StartWorker`, `DrainWorker`, `ReadStatus` and qualified host-only browser grant minting. Common composition creates one fresh run from validated configuration. A later headless host calls the same interface and uses a service supervisor.
- **Authority** Desktop verifies the platform owner for lifetime actions. A future supervised host checks its service identity. Access resolves archive principals and restricted worker identities. The worker cannot mint a workspace-wide principal from a browser request.
- **Secrets** Validated private configuration and provider/protector registration only. Concrete modules resolve their scoped secret when needed. Errors/status never include secret values, paths containing identifiers or content.
- **Bounds** Serialize start/stop, cap cancellation/drain time, and assemble finite limits for accounts, claims, I/O and request admission. Reconcile durable work on startup and after wake-ups. A fatal drain failure prevents an unsafe second start.
- **Transaction** Bind listeners, verify storage, acquire leases and shut down outside transactions. Each component operation uses Data for its own transaction.

### Desktop lifecycle

- **Interface** Start and confirm Stop, open browser, read/set diagnostic level, select/move the archive, restore the foreground/tray window, handle end-session. Keep controls and modal progress semantics in [desktop lifecycle](desktop-lifecycle.md). Coordinate the one-use exchange with Access under the [target launch transport](local-access.md#target-launch-credential-transport).
- **Authority** Local owner only, verified by Platform before admitting lifecycle commands, CLI diagnostics changes or second launch. Grant creation separately resolves the authorized application user/workspace through Access. No lifecycle command exposes archived content.
- **Secrets** Accept only instance handoff metadata and the transient proof data needed to authorize its own browser launch. No access to Telegram authorization or user sign-in secrets.
- **Bounds** One control window and one modal archive move, bounded handoff requests and progress reporting. Use a finite worker drain deadline. Surface storage pressure or interruption without accumulating pending UI commands.
- **Transaction** Stop the worker and close handles before archive copy/verification or locator switch. Window activities, copy, filesystem/IPC and browser launch run outside transactions.

### Diagnostics

- **Interface** Report sanitized category/severity/outcome, launch/run/build correlation and measured durations. Read/change active thresholds and keep age/size retention from the [logging contract](windows-diagnostic-logging.md).
- **Authority** Trusted modules can record redacted events. Desktop/CLI level changes need verified local lifecycle authority. Any later remote diagnostic administration requires its own scoped operation.
- **Secrets** No credential or content inputs. Retain broad categories and non-identifying correlation. Security audit has a separate scoped record.
- **Bounds** Bounded asynchronous writer, finite drain and independent seven-day/2 GB retention per the logging contract. Saturation exposes a degraded state and does not block the archive writer.
- **Transaction** Flush, rotate and clean up logs outside database transactions. Defer event writing until after admission or failure is known.

### Processor

- **Interface** Deferred. Submit/poll a processing attempt or admit a correlated callback, verify the typed result, and attach it to the source revision with provenance through Data and Media.
- **Authority** Require allowed egress, permitted source scope and cost reservation before submission. Use a scoped job principal and recheck its entitlement and fences when publishing. Verify later callback evidence before resolving a narrowly correlated result principal.
- **Secrets** Read only the configured provider credential and expressly permitted source bytes. Pass no Telegram secrets or unrelated archive data.
- **Bounds** Use bounded job claims, time/scratch budgets, durable provider limits, capped result envelopes and per-workspace spending ceilings.
- **Transaction** Record submission intent and reserve budget before network work. Commit accepted result/settlement under a current fence after external I/O.

### MCP Delivery

- **Interface** Expose read-only MCP tools through a loopback Streamable HTTP endpoint. Resolve the client principal from its bearer token and use the same application operations as the Viewer. Filter results and convey archived text and media as untrusted data. [MCP setup](../implementation/archive-assistant.md)
- **Authority** Access checks client, workspace, allowed Telegram accounts and read/admin grants, including revoked memberships. A local browser transport credential has a different purpose from a client grant. Cancel revoked work/delivery at operation admission.
- **Secrets** Only client authentication material for the selected transport. No Telegram sessions, provider secrets or live browser grants in tools/resources.
- **Bounds** Use capped clients, tool request sizes, concurrency, streamed response pages and write timeouts. Persist durable operations through Work.
- **Transaction** Protocol reads, writes and transport waits occur outside transactions. Commands and queries reuse the relevant Data operations.

### Archive Portability

- **Interface** Deferred. Start a scoped export, import or verification, query progress, stream a versioned integrity manifest and apply admitted records through Data. Local offline archive relocation remains a desktop operation.
- **Authority** Require explicit scoped export/import/verify operations. Recheck imported targets and reference mappings against the destination principal. Revalidate ongoing admission on each bounded unit. Restored credentials, controls and jobs convey no fresh authority.
- **Secrets** Exclude Telegram sessions, browser/client grants and live provider secrets from the portable archive. Custody of any later recovery keys follows the separate backup decision.
- **Bounds** Page metadata, stream bytes, reserve staging space and persist bounded checkpoints and resume progress. Cap import and verification concurrency and parsing sizes.
- **Transaction** Establish a consistent authorized export cut before streaming. Transfer and verify bytes outside database transactions. Commit import progress and validated scoped records in bounded atomic operations.

## Failure and restart behavior

- A lost command response is resolved by querying the recorded scope/revision/attempt. A retry never silently repeats an external action with an unknown result.
- Live and history inputs advance their own restart positions only when their required records commit. On failure discard speculative progress and resume from the committed position. Use explicit gap/coverage outcomes.
- A worker with a displaced generation or stale job attempt may leave staged bytes for reconciliation. It cannot attach them, overwrite a newer result or advance a checkpoint.
- A slow or revoked client cannot hold a database snapshot or extend notification retention. Resume from authorized replay or obtain a fresh scoped snapshot.
- A missing prior archive or unverified new folder becomes a recoverable stopped state. A recovered archive needs fresh verified source authorization where the old OS protection is unavailable.

## Acceptance handoff

Run the [Windows acceptance walkthrough](../planning/staged-delivery.md#windows-acceptance-walkthrough), [final ticket qualification](../planning/staged-delivery.md#final-overhaul-qualification) and [verification matrix](windows-mvp-threat-model.md#7-verification-and-review). Qualify the Windows MVP with its actual packaged application and default browser. Qualify other platforms in the [post-MVP validation plan](../planning/staged-delivery.md#post-mvp-validation-work). Apply later provider, headless, MCP and processing gates when the corresponding capability ships.
