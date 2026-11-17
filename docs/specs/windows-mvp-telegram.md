# Windows MVP Telegram transport and ownership

Status: user-confirmed direction, 2026-11-16; implementation and client-runtime evidence pending. Authority: [Choose Telegram transport and session ownership contract](https://github.com/SapkaLabs/TeleVault/issues/9). The human accepted all three recommendations: Grammers first subject to required checks, owner-provided application registration, and existing-account code/2FA login first.

## Selected direction and alternatives

Use Grammers as the Windows MVP transport, behind the account-management module. The [pinned capability report](https://github.com/SapkaLabs/TeleVault/blob/d21bcbd286d83e7cdf5f45b4ac5ec0ad7d431dfb/docs/research/wayfinder-telegram-capabilities.md) inspected 0.12.0; that is the evidence baseline, not a new latest-version check or production dependency lock. Record the exact selected versions and dependency licenses when building. Original TeleVault code remains independently implemented under MIT.

This favors the user's Rust preference and application-controlled session persistence. TDLib through FFI remains the alternative if a required login, protected-session, recovery or media check fails. Its broader authorization handling must be weighed against native C++ packaging and client-owned state. Do not silently switch transports, build two complete implementations, or assume their sessions are interchangeable. A failed feasibility gate reopens this decision with evidence and a bounded alternative.

The [actual Grammers seam experiment](https://github.com/SapkaLabs/TeleVault/issues/24) is required before freezing module interfaces and the delivery plan. It must distinguish real library calls from synthetic models. The [earlier intake experiment](https://github.com/SapkaLabs/TeleVault/blob/63167f1410f967d60644e7ceb72639be34ccf568/docs/prototypes/telegram-intake/README.md) exercised SQLite/process exits and an independent logic model; it ran neither Grammers nor TDLib.

## Application registration and browser login

The owner supplies their Telegram application `api_id` and `api_hash` once through authenticated browser setup. This registration identifies the client application and is separate from each connected Telegram account's phone/code/2FA authorization. Multiple connected accounts may use the configured registration while retaining separate sessions. The MVP does not depend on TeleVault holding bundled distributable credentials. App-registration acquisition is a human prerequisite outside TeleVault; it is not a request to provide secrets in chat or a promise of registration availability.

Protect the stored credential bundle under the owning Windows user's DPAPI boundary. Validate input at the setup boundary, redact logs/events, and never echo the hash after saving. Bind account authorization to its registration identity/revision; reject an in-place registration replacement while sessions still depend on it, explaining the need to disconnect/reconnect deliberately. Changing credentials must never silently reassign an existing session or clear archive content. Credential management UI details can follow this contract.

Prioritize login to existing accounts using Telegram-delivered codes and two-factor passwords, with clear retry, resend and cancellation behavior. Delivery method and resend timing come from the actual Telegram response; SMS and a successful login for every number are not guaranteed. QR and other optional modes are deferred. A method required for the intended owner's account is an MVP blocker, not a reason to exclude that account without discussion. Account creation, password recovery/reset and source-account deletion are not automatic fallbacks.

The browser sends authorized commands to the local backend; the backend owns Telegram authorization. Keep the attempt identifier and generation server-side, expose only the minimum supported challenge information, and keep input codes/passwords transient. After browser refresh, reopening the executable restores authorized access to status for the same attempt instead of starting a second Telegram login. Handle unsupported response variants as explicit unavailable/unsupported outcomes, never a process panic or an invented successful state. The researched convenience API loses some resend/delivery metadata; a supported raw-API path or upstream improvement must be demonstrated where necessary.

Cancellation invalidates the attempt's right to publish success immediately. Remote cancellation/revocation can be pending or fail. A late successful authorization must be quarantined from capture, with cleanup/reconciliation tracked explicitly; it cannot reactivate the account. The exact durable command/job mechanism belongs to the jobs decision. Disconnect, pause and retained archive behavior follow the [local access contract](local-access.md).

## One active owner for each connected account

One backend process in the MVP owns each workspace/account's client, sender pool, login attempt, source state and protected authorization. Multiple handles for one client are not distinct Telegram accounts. Do not open the same session concurrently through two owners. Use local instance/archive ownership plus a durable account generation; every asynchronous capture/checkpoint/download publication checks the current generation and applicable control/policy revision. No distributed lease service is required for the MVP.

Capture pause retains authorization; disconnect stops source work and attempts logout of TeleVault's session, retaining the archive. Confirm remote revocation or display pending/failed status before declaring disconnection complete. Other accounts and other Telegram devices remain unaffected. Backend shutdown stops I/O without implying logout; browser closure does not stop capture. Never interpret an unavailable session or data directory as permission to initialize an empty archive.

Use an application-controlled Grammers session adapter that protects the actual authorization bytes with current-user DPAPI and binds their expected workspace/account identity inside the protected payload. The inspected stock SQLite session stores authorization bytes without the accepted protection and cannot be used unchanged as secret storage. Peer cache, non-secret source state and protected authorization need explicitly versioned persistence and restart rules; the seam experiment determines the supported implementation. Avoid routine secret export and whole-session serialization into logs, diagnostics or recovery archives.

New PC/lost Windows profile recovery retains archive provenance and requires fresh Telegram authorization, as specified in the [threat model](windows-mvp-threat-model.md). Do not import live sessions from other clients or promise cross-library/OS session portability. Later server ownership/protection remains separate planning.

## Small account-module interface

These are design obligations, not Rust signatures or an invitation to build a generic transport framework. Keep library types, RPC exceptions and raw secret/session objects inside the module.

| Operation | Required contract visible to callers |
|---|---|
| Begin/advance/cancel login | Authorized workspace/account and attempt generation; explicit waiting/ready/cancelled/unsupported/failed status; no late success publication after cancellation |
| Discover chats | Paginated accessible names and disambiguating account/peer information before capture exists; stable scoped references; discovery does not authorize capture or acknowledge unsaved archive input |
| Observe selected chats / read history | Scoped observations with origin (live/backfill/reconciliation), source timestamps when known, observation time, source-position provenance and coverage warnings; live work prioritized |
| Commit source progress | TeleVault-controlled recoverable progress advances only with durable scoped intake/observations or an explicit durable policy outcome; stale owners fail the same transaction |
| Read media / refresh a reference | Scoped immutable revision identity, recoverable transfer state and explicit unavailable/error outcomes; renewed references cannot substitute a newer original for an older revision |
| Pause/resume/disconnect/status | Persisted control intent, independent accounts, observable pending/failed remote actions, no archive deletion as a side effect |

## Recovery, revisions and media

Preserve the accepted [captured-history policy](windows-mvp-policy.md): append distinct observed text/media transitions and source deletions, retain earlier captured bytes, and derive current views without allowing older backfill to overwrite newer live state. Duplicate delivery must not invent a revision; a later return to the same payload remains a distinct transition. Exact stable identity and projection ordering belong to [Choose archive identity, observed revisions and checkpoint invariants](https://github.com/SapkaLabs/TeleVault/issues/12).

Source position is scoped protocol state, not a maximum message ID, a single invented counter or a browser cursor. Preserve the needed peer/cache state for recovery. Separate client receiver synchronization and dialog-discovery writes from durable archive progress. Choose direct atomic observation commit or a durable intake stage based on the actual supported seam; the accepted contract does not require a broker or permanent raw-envelope journal.

On failed intake/storage writes, do not advance TeleVault's acknowledgement. Record known drops, too-long differences and potentially unobserved restart intervals; reconcile accessible current history without claiming it can recreate unseen edits/deletions or certify all gaps. If the library cannot make a loss observable, the user-facing coverage claim must reflect that limitation. Durable browser replay remains a separate application contract.

All media in selected chats remains supported policy. Refresh expired Telegram file references only against the same intended source/media revision; if bytes are no longer obtainable, preserve an explicit unavailable reason rather than attach a newer file. Resume only when identity, offsets/alignment and staged progress are compatible; otherwise restart the staged transfer safely. Verified immutable publication follows the [storage contract](windows-mvp-storage.md). Temporary source references and client caches are not the retained originals. Respect Telegram backoff independently per account and expose storage pressure without silently skipping large/unknown media.

## Required evidence and delivery consequences

The actual-client feasibility question is tracked in [Prototype Grammers protected session and checkpoint seams](https://github.com/SapkaLabs/TeleVault/issues/24). The smallest experiment covers public session persistence/protection, source-state write control, batch/first-item crash boundaries and authorization metadata access. It may conclude that a public offline injection seam is unavailable; that finding must name the remaining uncertainty and viable fallback. It cannot substitute fake calls for client evidence.

The eventual implementation acceptance plan must also exercise the full Windows workflow and failures below. Real-account validation requires separately authorized test-account arrangements; no account connection is authorized by this planning decision.

- Browser setup → supported code/2FA login → named chat discovery with an empty archive → explicit selection → immediate live capture plus accessible backfill → retained text/media changes → live viewer → policy change → restart/recovery.
- Two independent accounts; duplicate chat names; stale owner/attempt rejection; late authorization after cancellation; invalid/expired code, resend timing, wrong password and unsupported challenges; confirmed and failed logout.
- Inspect persisted actual client authorization for the accepted Windows-user protection, redaction and scope binding. Losing that protection context requires fresh login while archive data remains recoverable.
- First versus last update commit, repeated discovery, duplicates/reordering, overflow/too-long gaps and unverified crash windows. Show honest coverage while preserving every durably captured revision.
- Interrupted media transfer, reference expiration and refresh, unavailable old revisions, changed media, disk-full and restart. No cross-account result, corrupted publication or silent replacement of retained originals.

R01/R02/R06–R08/R15/R17/R19/R20 and applicable A01/A02/A05/A11/A13 drive these checks. R03 and broader platforms remain later delivery. No numeric throughput, capacity or timing target is newly accepted. This direction and its required evidence are sufficiently concrete to proceed with archive/job design; final implementation readiness remains gated by the unresolved seam and browser-handoff experiments.
