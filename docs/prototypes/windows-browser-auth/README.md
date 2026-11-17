# Windows browser authorization: bounded protocol experiment

Status: **candidate for human review, not an accepted security protocol or production implementation**. Asset for [Prototype Windows browser authorization and local handoff](https://github.com/SapkaLabs/TeleVault/issues/20). No product-scope change or human decision is recorded by this report.

## Question and proposed behavior

Can an executable automatically authorize its owner’s browser, including native media ranges and live updates, without granting access to bare visits or unrelated local services?

The candidate uses a tab-memory bearer grant, fetch-based SSE and a narrowly scoped service worker for native media. It requires reopening the executable after refreshing/closing a tab or reaching a 12-hour absolute lifetime. Capture and Telegram authorization remain independent. There is no idle timer, persistent browser credential or automatic renewal. The 12-hour and 60-second values below are **proposed engineering defaults**, not user requirements. The human must decide whether this inconvenience is acceptable before this behavior becomes a specification.

[Open the self-contained review model](review.html) by double-clicking it. It models proposed behavior; it does not prove security. The separate [browser instrumentation](browser.html), [HTTP probe](probe.py), [worker](sw.js), [page logic](app.js) and [Windows IPC probe](ipc/README.md) supply the actual observations.

## Candidate protocol

1. Acquire exclusive `127.0.0.1` **and** `::1` listeners on the same port before issuing any bootstrap. The prototype sets `SO_EXCLUSIVEADDRUSE`, disables address reuse and makes the IPv6 socket IPv6-only. Failure of either bind stops startup. No fallback opens the other service. Production may retry a fresh port only before issuing a grant.
2. Generate a fresh 128-bit hostname `tv-<random>.localhost` for each backend process. Require its exact Host including port; no Host-derived redirects. Owning only IPv4 is insufficient because localhost resolution can choose IPv6. A fresh unpredictable origin also prevents a previously registered worker at an old local origin from controlling this instance. The hostname is not authorization.
3. The same-Windows-user launcher uses the owner-only local named pipe to ask for a launch. The pipe rejects remote clients, preserves its sole server handle, validates client identity/elevation and gives the client Identification-level impersonation only. It returns a URL for the already-owned listener. There is no public HTTP mint-token endpoint. This trusts the owning Windows user, not a particular executable signed by that user.
4. Mint a CSPRNG 32-byte bootstrap, valid once for 60 monotonic seconds. Put it in a fragment on a distinct **nonsecret launch path**, so even a reused browser tab makes a full document navigation. The first page script clears the fragment with `history.replaceState`, then POSTs the bootstrap to the exact origin. Never log the fragment, request body, authorization header or full launch URL in a production launcher. The experiment prints only synthetic launch URLs for automation.
5. Exchange for a separate CSPRNG 32-byte grant held only in the page closure. It expires after 43,200 monotonic seconds; revoke/instance shutdown also invalidates it. No cookie, localStorage, sessionStorage, IndexedDB or CacheStorage contains the grant. A new or refreshed tab must launch again. Worker registration/code can persist; worker storage contains no grant.
6. API commands, snapshots and fetch-SSE use `Authorization: Bearer`, `credentials: omit`, `cache: no-store` and redirect rejection. Mutating requests require the exact non-null Origin. Every protected entry point resolves the workspace from the grant; caller IDs do not grant access. No credentialed CORS. Public shell/scripts contain no archive data.
7. For the allowed same-origin media route, the worker asks **only the initiating window client** for that client’s in-memory grant through a MessageChannel. The page responds only to its current controller. The worker has no global grant map and writes no credential storage. It creates a fresh same-origin request carrying the bearer and the original Range, with cookies omitted and redirects rejected. Missing client/grant/controller response fails closed after a 1.5-second bridge timeout. Client URLs include the canonical shell and the original nonsecret launch path because history replacement does not guarantee that `WindowClient.url` changes identically in every engine.
8. No native EventSource credential workaround or bearer in media/event URLs. Fetch reads SSE frames and treats authorized cursor rejection as explicit resync. Snapshot and replay stay subject to the [accepted jobs/events contract](../../specs/windows-mvp-jobs-events.md). This prototype uses an in-memory synthetic archive and events, not SQLite durability.
9. Commands recheck authorization atomically with publication. Revocation prevents subsequent command publication and subsequent event admission; an already-admitted frame or buffered media may still arrive/play. No claim of recalling content already delivered. An active stream checks the explicit retained floor on every turn, not just opening; pruning or exceeding its backlog bound returns resync. Network writes occur outside shared-state locks, and stream reservations have unconditional cleanup.

Responses set no-store, nosniff, no-referrer, same-origin resource policy and a restrictive CSP without inline scripts, framing or foreign connections. Active/unknown archive documents remain attachment-only under the [existing threat model](../../specs/windows-mvp-threat-model.md); this audio-only experiment does not implement the full media allowlist or downloads.

## Run the experiment

Prerequisites already present on this host: Python 3.12.10, Node 24.12.0 and .NET SDK 10.0.404. These are throwaway instrumentation dependencies, not proposed end-user dependencies or Rust framework selections.

```powershell
dotnet build docs/prototypes/windows-browser-auth/ipc/PipeProbe.csproj --nologo
python docs/prototypes/windows-browser-auth/ipc/probe.py
node docs/prototypes/windows-browser-auth/driver.mjs
```

Open the printed synthetic URL within 60 seconds; Enter stops the backend and pipe helper. The [driver](driver.mjs) also exports `start()` with `launch()`, `control()` and `close()` for instrumented runs. Always close helpers. Stdio-only controls can issue/expire grants, rotate the simulated auth instance, append/prune events or hold a command at its authorization/publication boundary. They are intentionally **not HTTP routes**. A `restart` control is an auth-state simulation, not an OS process restart. Separate process restarts were also exercised; no durable-storage claim follows from them.

## Observations on 2026-11-17

Actual Windows build: 10.0.26300. Chromium renderer: Chrome 152.0.7977.169, Electron 44.10.1, T3CodeBeta 0.1.9, isolated incognito profile. Browser interaction used T3 preview. This is Windows browser-engine evidence, **not standalone Edge/Chrome default-launch certification**. No Telegram connections or private data were used.

| Experiment | Observed result |
| --- | --- |
| Fresh owner-only pipe handoff | Parent-minted launch reached browser; bootstrap 200, authorized synthetic snapshot 200 |
| Cookie alternative | A synthetic `SameSite=Strict` cookie reached another port on the same hostname. No owner bearer accompanied it. Cookie-only port isolation rejected |
| Bare parallel tab | Snapshot 401 and native audio denied, while the authorized tab retained access |
| Native media | Browser loaded a generated 30-second WAV through an authenticated Range request; explicit 32-byte and 100-byte ranges returned 206 with exact lengths |
| Worker controller replacement | New controller obtained the initiating tab’s grant; protected range remained 206 without credential persistence |
| Browser storage | localStorage/sessionStorage empty; no IndexedDB databases or CacheStorage entries; no auth cookie |
| Fetch SSE versus native EventSource | Fetch stream received ready/invalidation frames. Native EventSource without a bearer was rejected |
| Foreign page / command CSRF | Cross-port browser fetches blocked; raw requests with missing/null/foreign Origin rejected 403 even with a valid grant |
| Host / tenant / cursor validation | Hostile Host 421; another synthetic workspace 403; future and expired cursor 409/resync |
| Bootstrap replay / expiry | Reused bootstrap 401; an already-expired issued bootstrap 401. Expiry used a forced deadline, not a 60-second wall-clock wait |
| Browser grant expiry | Forced expiration produced snapshot/media 401 and an authorization-lost frame followed by stream closure |
| Reload | No grant recovered from the browser; snapshot 401, media denied |
| Both address families | Authenticated snapshot 200 through explicit IPv4 and IPv6 connections; competing binds rejected EADDRINUSE for both |
| Occupied IPv6 endpoint before startup | Process exited 1 with bind failure and emitted neither READY nor a launch grant |
| Revocation/publication race | Stdio barrier held one command after initial auth; revoke then release produced 401 and sequence remained 0 |
| Active-stream retention race | Atomic append-and-prune advanced the retained floor beyond a connected reader; it received resync, not silent continuation |
| Bounded pending stream | Burst of 300 notifications beyond the 256-event limit produced resync and closure. This is backlog evidence, not a saturated TCP write test |
| Windows pipe boundary | Three handoffs, protected owner-only DACL, competing first/second-instance rejection, name retention, invalid-command rejection and restricted-token denial; see [IPC evidence](ipc/README.md) |

[Redacted trace](browser-trace.json) records classifications and HTTP outcomes. [Browser results](browser-results.json) records intermediate browser observations, including superseded candidates. The [final fresh-process browser check](final-browser.json) confirms the corrected launch path, cleared fragment, protected native audio and empty credential storage. These files contain no owner grants, bootstrap values or Windows account SIDs. Repeated fresh processes were used as the design changed; results are explicitly separated from unrun acceptance checks.

### Findings that changed the candidate

- Rejected the initial stable `127.0.0.1:<port>` origin: an earlier service worker could survive at a reused origin. Added a per-instance random hostname.
- Independent adversarial review found the IPv6 endpoint unowned. Added exclusive ownership of both loopback families and exercised occupied-endpoint failure.
- Review found command revocation, retention-floor and lock-held-write races. Added atomic publication authorization, per-turn/per-frame cutoff checks, explicit floor checks and transport cleanup outside shared locks. The deterministic revoked-command and active-pruning cases then ran.
- Reusing a tab with only a changed fragment did **not** rerun bootstrap logic; the old tab stayed unauthorized. Added a distinct nonsecret launch path, immediately canonicalized by the script. The worker’s client-route allowlist was then corrected to admit that initial document path. The final artifact includes both corrections.
- The browser sometimes sent a referrer during a worker update despite page response policy. No fragment or grant is a legitimate HTTP referrer; diagnostics retain only its presence. Full browser-history/session-restore and OS launch exposure are separate gates below. `replaceState` is not proof of forensic erasure.

## Alternatives and implications

- **Cookie session:** simpler native media/EventSource support, but cookie port isolation is false. A random hostname alone does not turn cookies into port-bound credentials. Not selected for this candidate.
- **In-memory bearer plus resource URLs:** simpler media element integration but puts resource capabilities in URLs and creates a separate expiry/leakage contract. Not explored further because the worker path served native ranges without media URL credentials.
- **Download each whole file as a Blob URL:** small-demo friendly, but unsuitable as the general range/large-media contract.
- **Persistent browser grant / worker-wide grant:** easier refresh behavior, but expands credential lifetime or lets another tab inherit authorization. Not the proposed MVP behavior.
- **Native shell, installed certificate trust or separate application password:** outside the already-agreed simplest local-browser access direction. None was installed or configured.

The worker adds real browser complexity. It earns its place only if the implementation reproduces range handling, per-client isolation and lifecycle checks in supported Windows browsers. If that gate fails, reopen this decision; do not ship a media URL bearer or relax authorization silently.

## Unrun gates and explicit limits

These remain required before claiming a production protocol works. A human accepting the review model does not satisfy these gates.

- Actual Windows executable/default-browser launch and reopening, standalone supported Edge/Chrome versions, fresh/existing browser profiles, localhost resolution/proxy behavior and IPv6-disabled hosts. The prototype fails closed if either loopback bind is unavailable; it does not establish an acceptable IPv6-disabled fallback.
- Forced service-worker process termination (controller replacement ran), browser session/history restore, copied initial launch links, cleanup of old origin registrations and OS/browser URL recording. Transient bootstrap exposure is minimized, not erased from all system history.
- True second Windows user, alternate elevation and actual remote pipe client. Restricted-token denial and descriptor inspection are narrower evidence; no users/security policies were created or altered.
- Actual blocked network writes, byte-limit behavior, overall/per-grant stream ceilings, client disconnect/header-write failures and fault injection during response admission. Already-buffered bytes cannot be revoked.
- Durable SQLite snapshot/high-water consistency, restart with a persisted archive/event fixture and preserved epoch, retention limits and production resnapshot/reconnect backoff. The synthetic archive is in memory and is not proof of the jobs/event-storage contract.
- Production HTTP bounds (headers, connections, body deadlines, rate limits), bounded bootstrap/grant collections, request cancellation, full authorized downloads/content-type allowlists, TLS/server mode and Rust package/adapter selection. Python’s small instrumented server is deliberately not the implementation to ship.

Requirements traced: R02/R05/R07/R10/R18/R19; A01/A03/A05. [Local access](../../specs/local-access.md) and [security policy](../../specs/windows-mvp-threat-model.md) remain authoritative accepted policy. No existing accepted specification is replaced by this candidate.

## Primary references consulted

- [RFC 6265 §8.5](https://www.rfc-editor.org/rfc/rfc6265.html#section-8.5): cookies lack port isolation.
- [RFC 6761 §6.3](https://www.rfc-editor.org/rfc/rfc6761.html#section-6.3) and [Secure Contexts](https://www.w3.org/TR/secure-contexts/): localhost names and potentially trustworthy local origins; deployed resolver/browser behavior still needs measurement.
- [Service Workers specification](https://www.w3.org/TR/2026/CRD-service-workers-20261117/): client identifiers, messaging, fetch interception and event-bound worker lifetime.
- [HTML EventSource interface](https://html.spec.whatwg.org/multipage/server-sent-events.html#the-eventsource-interface): constructor has no arbitrary authorization-header option.
- [Microsoft socket exclusivity](https://learn.microsoft.com/en-us/windows/win32/winsock/using-so-reuseaddr-and-so-exclusiveaddruse): listener ownership, including the significance of address families.
- [Microsoft PipeOptions](https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.pipeoptions?view=net-10.0): current-user and first-instance mechanisms; detailed IPC sources are in its report.
