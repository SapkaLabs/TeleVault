# Windows MVP durable work and browser catch-up

Status: user-confirmed behavior, 2026-11-17; design obligations and initial engineering defaults, not implemented or benchmarked guarantees. Authority: [Choose durable jobs, committed events and replay guarantees](https://github.com/SapkaLabs/TeleVault/issues/13).

The user accepted automatic retries with increasing delays and visible failures needing attention, plus a bounded browser notification log with automatic snapshot refresh when replay is no longer available. Retained message/media history remains authoritative archive content. This contract extends the accepted [archive](windows-mvp-archive.md), [storage](windows-mvp-storage.md), [policy](windows-mvp-policy.md) and [Telegram ownership](windows-mvp-telegram.md) contracts for the Windows executable MVP.

## Durable jobs and atomic outcomes

Use the existing SQLite database for logical jobs, execution attempts, desired/applied configuration revisions and committed browser events. Run bounded workers within the single owning backend. The MVP requires no separate broker, scheduler service or database server. Network calls and file transfers occur outside database transactions.

A logical job identifies required work independently of the worker or retry: workspace, connected account, operation kind, immutable target revision or scan identity, and relevant operation parameters/version. A unique scoped key prevents repeated observation processing from enqueuing the same logical operation twice. Retries get fresh attempt IDs, not new logical jobs. A new media revision is a new target; a refreshed download reference for the same revision is not. Store capture provenance and applicable policy revisions separately from the stable work identity, and re-evaluate current controls at claim and publication.

The transaction admitting archive input records its observation/intake, required job intent and recoverable source progress together. UI-visible mutations and their browser event records commit together. If a projection is asynchronous, the admission transaction records durable projection work, and the projection transaction records the view change and its event; an earlier “intake accepted” event must not claim that the view is already updated. No successful commit may depend on a best-effort later enqueue or in-memory notification.

Claim an eligible job in a short transaction that verifies scope and account generation, increments its attempt/fencing token, records ownership/expiry and changes its durable status. Only the current unexpired token may renew, complete or publish a result. Compare the token and current control generation in the same transaction that records outcome, attaches any verified media, updates relevant progress and appends the browser event. A stale completion is rejected even if its network request succeeded. A duplicate completion with the same recorded successful attempt returns the recorded outcome without a second logical effect/event.

Execution is at least once: an interrupted attempt may repeat source reads or file verification. Completion effects are duplicate-safe; this is not an end-to-end exactly-once promise. Never retry an uncertain external side effect as though it were a read. Remote logout follows its restricted reconciliation path; later paid providers and callbacks require their own idempotency/ambiguity contracts before activation.

## Status, retry and control semantics

Persist explicit status plus reason and progress; avoid an ambiguous single “failed” flag.

| Status | Meaning and next action |
|---|---|
| Ready | Eligible work waiting for bounded capacity |
| Running | One current attempt owns a claim; progress is provisional until durably verified |
| Retry scheduled | Unexpected recoverable failure; persisted next eligible time and remaining retry budget |
| Waiting for condition | Offline, Telegram wait, storage pressure/unavailability, source access or reauthentication; retries await that condition |
| Paused by owner/policy | Account pause or chat deselection blocks source work until the owner makes it eligible again |
| Needs attention | Retry budget exhausted, invalid input, integrity failure or another actionable error; reason and explicit Retry/recovery action remain visible |
| Source unavailable | Intended historical bytes cannot currently be obtained; preserve the media revision and reason, allow an explicit recheck when meaningful |
| Complete | Verified outcome and durable references committed |
| Cancelled or superseded | This work is no longer applicable; no late attempt can publish it as successful |

Known waits do not burn the unexpected-failure budget. Recheck connectivity/storage without repeatedly issuing failing transfers; honor source-specified retry times. A lack of network access is not proof of source deletion or permanent unavailability. Auth loss requires fresh verified authorization where applicable. A manually paused/deselected account/chat stays blocked when a wait expires or the executable restarts. Re-evaluate all applicable blockers; clearing one does not clear another.

After five consecutive unexpected failed/interrupted attempts without durable useful progress, put the affected job into Needs attention. Delays before attempts two through five are 1, 5, 30 and 120 seconds, each with an added random 0–20% delay. Source-imposed longer waits take precedence. These are initial engineering defaults, not a user-specified SLA. Persist retry episode, count and eligibility time; ordinary restart must not reset the budget or bypass a wait. Successful verified progress can start a new failure episode; a receipt or repeated unverified byte count cannot. Graceful shutdown and deliberate pause do not consume failure attempts; unexplained repeated crashes do.

Manual Retry starts a new recorded episode for the same logical job after rechecking identity, source availability and current controls. It cannot bypass pause, quota, auth, scope or an integrity error requiring repair. Other jobs/accounts continue when their prerequisites remain healthy. A corrupt archive database is a store-level failure, not permission to keep issuing source requests without durable intake.

Account pause/deselection is recoverable suspension, retaining safe staged progress. Disconnect immediately blocks ordinary source jobs while allowing only the restricted session-revocation/cleanup operation. Cancellation or supersession revokes the attempt's publication authority durably before signalling best-effort cancellation to I/O. Already committed observations remain in the archive; projecting them is not new source capture. Neither Cancel nor Retry deletes retained history or originals.

## Scheduling, storage pressure and restart

Separate prompt intake/control processing from bulk media/history transfers so a large file does not occupy the only path for saving live updates. Page durable work into memory; do not materialize the entire archive backlog or create one in-memory task per media item. Source queues remain bounded and pressure/loss visibility follows the separate client feasibility contract.

Initial defaults are two active bulk work quanta globally, at most one per account, and at most one backfill quantum globally. A quantum is one bounded history page or one supported bounded media chunk, not a complete multi-gigabyte file. Round-robin eligible workspaces/accounts within each class; prefer live-related work, but after four foreground selections give eligible backfill a turn. These scheduling weights do not impose hard throughput shares or forbid using otherwise idle capacity. Yield and recheck controls at quantum boundaries; authentication/control traffic and durable intake are not forced behind bulk files. The actual chunk/page sizes must respect the pinned client interface and be bounded in the implementation.

Read at most 100 candidate jobs per scheduler scan. Use in-process wake-ups for prompt response and a one-second fallback reconciliation while the backend is active. The durable database is authoritative when a wake-up is lost. Reconcile desired configuration, eligibility and queue state on startup, on wake-up and through that fallback; acknowledge a configuration revision as applied only after the relevant workers' effective state and stale-work fences match it. An unrelated older revision cannot overwrite newer desired state.

Claims expire after 30 seconds without renewal; a healthy running worker renews every 10 seconds. Use monotonic time for live-process timers, persisted UTC eligibility/expiry for restart interpretation, and a new process/account ownership generation to fence all prior claims on restart. A clock jump can affect scheduling but must not grant an old token authority. Graceful shutdown stops new claims, requests bounded I/O cancellation and commits known safe progress; abrupt shutdown leaves uncertain attempts for reconciliation. Never hold an SQL transaction open while awaiting shutdown/network/file completion.

Before retrying an interrupted transfer, reconcile its scoped intended revision, recorded verified offsets, unique staging/published object key and actual files. Resume only compatible verified progress; otherwise safely restart staging without overwriting a retained original. A published object with no SQL reference remains an owned recovery candidate. Completion attaches it only after identity/integrity and current controls pass. A committed reference with missing/corrupt bytes becomes repair-needed, never a false completed download. Duplicate verification/attachment cannot create a second logical completion. Cleanup requires proof that no history reference or active work needs the bytes.

Reserve an initial 512 MiB per archive volume for database/WAL/control/recovery operations, in addition to outstanding media reservations. Admit known-size staged transfers only if remaining required bytes plus verification/copy overhead, existing reservations and reserve fit. For unknown sizes, grow reservations one bounded transfer chunk at a time; do not introduce a universal file-size exclusion. Pause affected bulk work when it cannot reserve space. Recheck free capacity every 30 seconds while waiting and on an explicit retry/storage change. Resume only when the required reservation plus an additional 128 MiB margin fits. These tunable conservative defaults need validation on the packaged Windows build; free-space checks race with other writers, so failed writes still fail closed.

If durable intake/configuration writes cannot proceed, stop acknowledging source progress and expose storage failure using non-content diagnostics. Preserve uncertainty about inputs that could not be saved. Do not spend the reserve on more media, delete retained originals to make room, reset a missing archive, or resume user-paused capture. New-profile restore additionally requires the established fresh-authorization/identity checks before any restored source job becomes eligible.

## Committed browser events

Use a SQLite event table as the transactional outbox and replay log for UI-visible committed changes. Each row includes workspace scope, account scope where relevant, a monotonic workspace sequence, archive/stream epoch, event/schema version and small resource identifiers/revisions. Allocate sequences transactionally; gaps are allowed but cannot be mistaken for missing messages. Keep message bodies, credentials, private media paths and raw client payloads out of these notification envelopes. Authorized queries fetch content from the archive.

The stream identity combines archive identity, epoch and workspace. Restore/replacement of the archive or an incompatible stream reset rotates its epoch so old browser cursors cannot accidentally match a reused sequence. Restart of the same healthy archive preserves the event stream, but browser authorization still follows the instance-bound access policy; reauthorize before replay. Validate cursor format, scope, epoch and bounds under the current principal. Cursors are positions, never read capabilities. Reject cross-workspace/malformed/future cursors; stale or old-epoch cursors receive an explicit resync response. Recheck authorization during replay and delivery, and invalidate subscriptions on grant/session revocation.

Initially retain at most 24 hours, 10,000 events or 16 MiB of serialized event payload per workspace, whichever requires trimming first. Limit one event envelope to 16 KiB; summarize larger changes as scoped resource invalidations. Enforce count/byte limits as part of append/prune transactions, and age expiry during maintenance and replay checks. Track the retained floor durably. These are engineering limits, not a promise that every browser can replay a full day. SQL page/index overhead and WAL are additional storage costs.

Expired browser notification rows may be pruned without waiting for disconnected readers. This pruning never removes captured observations/media, required unfinished jobs, final availability/provenance, unresolved failures or account control state. Retain logical job outcome/error summaries with their targets; any later attempt-detail compaction must preserve the information needed for recovery and provenance and has not been authorized as archive deletion. No browser needs to remain connected for capture or work to continue.

## Snapshot, replay and slow clients

Use authorized fetch-based SSE with ordinary HTTP commands and an explicit tab-memory bearer, selected through [Prototype Windows browser authorization and local handoff](https://github.com/SapkaLabs/TeleVault/issues/20). The [access contract](local-access.md) records the one-use bootstrap, 12-hour absolute browser grant and executable reopening after refresh/closure/expiry. Native EventSource does not supply the required arbitrary header interface, and cookies do not isolate loopback ports. Do not put bearer credentials in event URLs. WebSockets add no required bidirectional capability to the current MVP workflow; reconsider only with a concrete need or protocol incompatibility.

Snapshot handoff must not create a gap:

1. After authorization, read the current requested view and event high-water mark H from the same consistent SQLite read snapshot. Return the view, its applied revisions and scoped stream cursor. Keep that read transaction bounded to the requested page/view, not the whole archive.
2. Install the snapshot in the browser, then consume authorized committed events after H. Events appended during snapshot transmission remain replayable. Page results used later have their own snapshot/cursor semantics; do not pretend independently fetched pages form one historical database snapshot.
3. Deduplicate deliveries by scoped stream cursor and apply resource revisions monotonically. Repeated notifications may trigger harmless rereads; they cannot duplicate timeline observations or roll a resource backward. Advance the client cursor only after applying the delivered event/invalidation.
4. If H or a saved reconnect cursor falls behind retention during handoff, return resync and obtain a new snapshot. Never silently skip to the latest cursor. After three consecutive unsuccessful handoffs, show a recoverable reconnecting/refresh-needed state with backoff instead of spinning or claiming a complete live view.

The same rule applies when the browser was closed for longer than the retained window. Refresh the current authorized view automatically, preserving selected account/chat and a stable message anchor where possible. If the anchor is no longer in the requested view, explain that the view refreshed rather than inventing its former position. Archived edits/deletions remain queryable through retained history; missed ephemeral progress percentages need not be replayed forever.

Bound each subscriber's application queue to 256 event envelopes or 1 MiB, whichever comes first; stop enqueueing and close/resync a slow subscriber at the bound. Bound transport writes as well, with a 15-second stalled-write timeout. Limit concurrent streams to four per browser grant and eight per MVP backend; excess clients get a retryable capacity response, not unbounded allocation. These defaults must be measured/tuned with the actual supported browser and credential protocol. A slow/disconnected browser cannot block an archive transaction, extend retention indefinitely or reveal another account/workspace's resources.

Progress notifications may be coalesced: ordinary running-byte progress is persisted/emitted at most once per job per second, plus status transitions, safe checkpoint boundaries and completion. Any displayed unverified amount is provisional. Final state comes from durable records and remains correct if intermediate progress notifications expire. Heartbeats can indicate stream liveness but do not claim new archive data or advance an archive/source checkpoint.

## Evidence, alternatives and later delivery

Use the following acceptance matrix in the real implementation. It specifies observations, not tests already executed by this planning session. Measure commit-to-display and interrupted-work recovery on the documented Windows build and report the measurements; no numerical latency or recovery SLA has been accepted.

| Trigger | Observable result |
|---|---|
| Crash before/after admission or completion transaction | No outcome/checkpoint without its required work/event intent; replay reconstructs committed effects once logically |
| Crash after file publication, before media reference commit | Owned orphan is verified and reconciled; no partial/wrong revision is reported available |
| Two workers claim/complete one logical job; old account owner finishes late | At most one current claim can publish; stale and duplicate completion cannot overwrite state or emit extra completion |
| Unexpected failures, restart during delay, fifth consecutive failure | Persisted delays/budget survive; Needs attention with manual Retry appears; unrelated work proceeds |
| Offline, Telegram wait, disk pressure, auth loss or explicit pause | Correct condition displayed; only cleared eligible conditions resume; source wait and user pause are never bypassed |
| Lose configuration wake-up; change policy during transfer | Durable reconciliation applies the desired revision; obsolete work cannot publish or restart capture |
| Sustained live work plus older backlog in two accounts | Live intake remains serviced; bounded scheduling gives both eligible accounts and backfill progress |
| Disconnect browser before/after commit; duplicate stream delivery | Committed replay or explicit snapshot resync; no fake archive edit and no silent gap |
| Append/prune concurrently with snapshot handoff; cursor expired or epoch changed | Consistent snapshot/cursor, replay after its mark, or explicit bounded resync; no arbitrary jump |
| Slow browser, many tabs, revoked session or forged workspace/cursor | Bounded buffers/streams; capacity response or resync; unauthorized events/content never returned |
| Trim notification log while historical edits/media and pending/failed work exist | Archive history, originals, required work and meaningful final/error state remain intact |

R03–R06/R10/R15–R19 and A03–A06/A08/A09/A13 trace the full decision, with distributed/provider cases staged after the Windows MVP. The [intake experiment](https://github.com/SapkaLabs/TeleVault/blob/63167f1410f967d60644e7ceb72639be34ccf568/docs/prototypes/telegram-intake/README.md) is limited SQLite/model evidence; it does not exercise this scheduler, browser protocol, Windows media crash recovery or actual Grammers behavior. The browser direction now has bounded evidence, but its [remaining release gates](local-access.md#browser-protocol-release-gates), including actual durable snapshot/replay and network backpressure, remain required. The [accepted Grammers decision](https://github.com/SapkaLabs/TeleVault/issues/24) requires a generation-checked commit for each complete batch and its eligible restart position. Schedule reconciliation after interruptions and periodically during capture. Report synchronization health and historical coverage separately.

Rejected MVP alternatives: an in-memory-only queue loses required work on crash; infinite automatic retry conceals persistent failure; retry-everything ignores pause and remote side-effect uncertainty; an unbounded notification history/buffer lets absent browsers consume resources; trimming archive observations to manage notification pressure violates retained-history requirements. A separate broker/cluster would add deployment work without being required by this local contract. WebSocket framing alone solves none of durability, authentication, replay or backpressure.

Later server deployment retains scoped logical jobs/attempt fencing and atomic outbox obligations, but must validate claims/leases on the selected server database and multi-host clock/failure model. Remote wake-ups remain hints, never durable work or acknowledgements. Provider submission/callback idempotency belongs to the [processor contract](https://github.com/SapkaLabs/TeleVault/issues/14); server storage belongs to the [server backend decision](https://github.com/SapkaLabs/TeleVault/issues/22). The [staged plan](https://github.com/SapkaLabs/TeleVault/issues/17) must require corresponding integration evidence before those stages ship, without making a working cluster or paid provider an MVP prerequisite.
