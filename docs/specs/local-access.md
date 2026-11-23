# Windows MVP access and Telegram-account ownership

Status: access policy resolved on 2026-11-12 in [Choose workspace access, Telegram ownership and MCP permissions](https://github.com/SapkaLabs/TeleVault/issues/7); browser relaunch/expiry behavior accepted on 2026-11-17 in [Prototype Windows browser authorization and local handoff](https://github.com/SapkaLabs/TeleVault/issues/20). The production Windows handoff and its six browser gates have [candidate-specific qualification evidence](https://github.com/SapkaLabs/TeleVault/pull/53). The human delegated the simplest approach that preserves security and approved the account-control meanings.

## Identity and access boundary

The local launch flow issues a principal for the local application user's authorized workspace and Telegram accounts. The Windows MVP used one owner and one workspace. The overhaul applies the [shared Access module](module-interfaces.md#access) to this flow. The local workflow trusts the launching OS profile and uses no separate TeleVault password.

The owner can administer and view that workspace's accounts and archive. Preserve explicit workspace and account ownership in metadata, sessions, jobs, blobs, queries and browser events. Resolve the principal and allowed workspace on the server; a supplied workspace ID or possession of a blob identifier is not authorization. Use shared application authorization for supported commands and reads, including media and event delivery.

The foundation resolves local users from workspace memberships and applicable grants. The Windows MVP UI remains the historical one-owner example. A future remote sign-in or MCP client must use the same application operations and its own approved admission method.

## Launch and browser-session lifecycle

**Open browser** and executable relaunch both open the default browser and ask the owner to enter the tab's code in the desktop window. Confirmed service Stop invalidates browser access and closes the listeners. The resident window can start a fresh service and approve a new tab. [Desktop lifecycle](desktop-lifecycle.md)

- Bind the backend to loopback only. Own the listening socket before opening the browser; a port collision must not redirect the user to an unrelated local listener.
- A legitimate local launch creates a cryptographically random, short-lived, one-use bootstrap authorization for the intended application instance. Exchange it for an authenticated browser session. A page merely visiting the listening address cannot obtain owner access.
- Do not place lasting session credentials in URLs, persistent browser storage or logs. The final bootstrap handoff must minimize and clear transient exposure; raw Telegram authorization, codes and 2FA secrets never enter launch URLs.
- Authenticate protected HTTP, media and browser-event requests. Check exact intended Host/Origin boundaries, prohibit broad credentialed CORS, apply CSRF protection to state-changing commands and keep GET/HEAD free of command side effects. Treat archived text and media as untrusted data: active/unknown documents are attachment-only without a separately reviewed isolation design; permitted previews require authoritative response types and nosniff. Capturing every media format does not authorize same-origin script execution or automatic opening.
- Reject replayed/expired bootstrap authorization and invalid/revoked sessions. A browser session is bounded by the running backend instance and can be explicitly revoked; quitting or restarting that instance invalidates its browser grants.
- Closing a browser tab does not stop capture or revoke persistent Telegram authorization. Reopening through the executable can establish browser access again while retaining the running archive state.
- When an instance is already running, reopening the UI must use an owner-authorized local handoff. Do not add an unauthenticated HTTP endpoint that hands out a fresh owner token.
- Failure to establish an authorized browser session must fail closed; no password-free mode may disable authorization as a fallback.

The historical Windows protocol and the target release gates follow below. Cookie/SameSite behavior must not be assumed to isolate different loopback ports or local services. A successful automatic launch alone is not security evidence.

## Accepted browser behavior and selected protocol direction (2026-11-17)

The human explicitly accepted reopening TeleVault's executable after refreshing/closing the tab or reaching a 12-hour browser-access limit, while capture and Telegram authorization continue in the backend. Reopening contacts the existing instance; it does not start a second archive owner or require Telegram login again merely because browser access expired. After authorization, resume the existing server-side login/configuration/work state. Do not restart a Telegram login attempt on browser refresh.

The following record the historical Windows MVP mechanisms supported by the [immutable prototype report](https://github.com/SapkaLabs/TeleVault/blob/aab8f9af131e6edc1c6f55bd6a9ad38d101a6c2c/docs/prototypes/windows-browser-auth/README.md), subject to the release gates below. The human's verdict accepts the behavior and outstanding checks; it is not a claim that they specified or tested each API or numerical implementation default.

- Exclusively own both `127.0.0.1` and `::1` listeners on the same port before opening a browser or minting a bootstrap. Use a fresh CSPRNG 128-bit `tv-<random>.localhost` hostname per backend process and exact Host/Origin validation. A previously registered service worker at a reused origin must not control the new instance. Fail closed if required listeners cannot be owned; an IPv6-disabled fallback is not established.
- Reopen through a local-only named pipe with an explicit protected current-user DACL, first/sole-instance ownership, remote-client rejection and client identity/elevation checks. Keep its handle across requests. The client validates the server owner and grants Identification-level impersonation only. This trusts the Windows owner, not an independently authenticated executable identity.
- Mint a CSPRNG 32-byte bootstrap valid once for 60 monotonic seconds. A distinct nonsecret launch path forces document navigation even if the browser reuses a tab. The first page script removes the fragment with `history.replaceState`, then exchanges the bootstrap by exact-origin POST. Production launch/HTTP logs must never record the full launch URL, fragment or request body. Minimized transient exposure is not forensic erasure.
- Exchange for a separate CSPRNG 32-byte bearer held only in that tab's memory, with a 43,200-second absolute lifetime, no idle timer and no automatic renewal. No authentication cookie, localStorage, sessionStorage, IndexedDB, CacheStorage or worker-wide grant map. A bare visit or another tab cannot inherit the grant. Process restart/revocation invalidates it.
- Use explicit Authorization headers for API commands, snapshots and fetch-based SSE; omit cookies, prohibit redirects and prevent caching. Mutating requests require the exact non-null Origin. Resolve permitted workspace/account operations server-side; the URL/resource ID never grants access.
- For supported native media requests, a narrowly scoped service worker obtains the grant only from the initiating authorized window through a MessageChannel. It forwards authorized same-origin Range requests without cookies or URL credentials. Missing client/grant/controller response fails closed; the prototype used a 1.5-second bridge timeout. Worker registration/code may persist, but credentials do not. Active/unknown content still follows the attachment-only/safe-preview boundary.
- Authorize command publication atomically with the state change. Stop admitting new stream frames after revocation and check retention floors throughout a subscription. Bounded transport writes stay outside archive/state locks. Already-admitted network bytes and already-buffered media cannot be recalled; subsequent protected requests fail.

Cookie-only sessions were rejected because cookies do not isolate ports. Native EventSource does not provide the required arbitrary header interface. Whole-file Blob downloads do not provide the general large-media/range contract, and URL media capabilities introduce separate exposure/lifetime concerns. Persistent browser credentials or worker-wide grants would change the accepted lifecycle/isolation trade-off. These alternatives remain reasons to reopen the decision if the chosen bridge fails its supported-browser gates, not silent fallbacks.

## Target launch credential transport

The owner approved native code entry for Part 4 on 2026-11-22. Automatic startup, executable relaunch and **Open browser** open a URL carrying the owned local origin and a nonsecret navigation identifier. Grant, proof, code and archive content stay out of URLs, including fragments.

The browser tab generates a random 32-byte proof in memory. It submits the SHA-256 digest in an exact-origin POST and displays the returned eight-digit code. The trusted desktop dialog accepts the code for its current launch and selects the matching proof digest. Other challenges for that launch are discarded. Only the selected tab can exchange its original proof for a bearer. Approval and exchange share a 60-second monotonic deadline. Cancel discards the launch, and a successful exchange consumes it. The worker admits up to 32 launches, eight challenges per launch and 64 active grants.

Visiting the loopback address or copying a launch URL conveys no authority. A copied tab may present its own challenge while the launch is pending. Enter the code from the tab you opened. The browser keeps the grant in the document's memory and clears access on navigation, including history restoration. Refresh, expiration, tab lock and service restart require a fresh approved launch. Run the replay and tab-selection checks with synthetic proofs before release.

## Browser protocol release gates

The historical November prototype and Windows qualification exercised owner-only IPC and synthetic data on particular Windows candidates. Repeat all six gates on the final Windows package. Run applicable platform equivalents when another OS enters post-MVP qualification. Keep the accepted launch, reopen, Stop, restore and expiry behavior. [Windows qualification results by gate](https://github.com/SapkaLabs/TeleVault/pull/53)

1. Actual executable/default-browser launch/reopen on the supported Windows/browser versions and profiles; localhost/proxy/address-family behavior, occupied-port handling and IPv6-disabled failure behavior.
2. Browser history/session restoration, copied launch links, expired/replayed proofs, no credential or content in launched URLs, old-origin cleanup and forced worker termination. A copied URL or another tab alone cannot mint a grant.
3. True second-user, alternate-elevation and remote-pipe cases on Windows. A later OS must document and run the analogous owner/session and local-endpoint cases. Restricted-token denial and actual DACL inspection are narrower completed evidence.
4. Blocked TCP writes, byte/count/connection ceilings, disconnect/header-write failures and response-admission races. Backlog resync was exercised; network saturation and the full resource envelope were not.
5. Persisted SQLite snapshot/high-water/replay and archive epoch across an actual restart, including authentication loss, foreign/future/expired cursors and resnapshot backoff. The prototype's event store was in memory.
6. The full authorized media/download allowlist, all required Range behavior, UI lock/reopen recovery, and production HTTP input/deadline/rate limits plus bounded bootstrap/grant storage. Replay and buffer limits follow the [jobs/events contract](windows-mvp-jobs-events.md).

Failure of a required gate reopens the mechanism before release; it never justifies disabling authorization. Preserve the [MVP threat model](windows-mvp-threat-model.md#4-browser-and-local-handoff-contract) and broader account-control checks below.

## Account controls

- **Pause capture:** suspend that account's capture while retaining its Telegram authorization, selections, archived content and recoverable work position. Resume must not require another Telegram login unless Telegram has separately revoked the session.
- **Disconnect account:** stop its source work immediately and log out/revoke the Telegram session belonging to TeleVault. Retain existing archived text/media and their account provenance. Other connected accounts and other Telegram devices' sessions are unaffected by this command.
- **Disconnect pending:** if revocation cannot be confirmed, show a pending/failed result and prohibit capture using that authorization. Retry the revocation through a restricted path; do not report successful remote logout merely because local work stopped. Protected persistence and cancellation/retry details belong to the account/security/job contracts.
- **Disconnected:** the TeleVault Telegram session has been revoked or is confirmed already invalid, and the corresponding usable local authorization has been removed. Reconnecting requires a fresh supported authorization flow; archive retention does not depend on remaining logged in.
- **Delete archive:** a separate, explicitly confirmed content-removal action. Pause, disconnect, application logout and executable shutdown do not imply archive deletion. Exact deletion/retention behavior, if exposed in the MVP, belongs to the [policy decision](https://github.com/SapkaLabs/TeleVault/issues/10).

Before asynchronous capture/login results can publish, respect the current account control state. Late completion after cancellation or disconnect cannot silently reactivate the account. The transport and durable-work contracts define the enforcement mechanism.

## Evidence required before claiming the controls work

These checks cover R05–R08/R18/R19 and A01/A02/A03/A05. See the [reviewed Windows implementation and evidence](baseline.md#windows-implementation-status).

1. Fresh executable launch opens the owner UI; a second launch safely reopens it. An unrelated occupied port cannot receive a bootstrap grant.
2. Bare-address, unauthenticated, expired, replayed and old-instance access cannot read content, media or events or execute commands.
3. A synthetic foreign web origin, hostile Host header, forged workspace/blob ID and another synthetic workspace's resources are rejected. Test state-changing requests with missing/null/untrusted origin information and invalid CSRF proof.
4. Validate the chosen credential transport against cross-port loopback services, browser history/referrer exposure, storage/log leakage and the supported browser behavior. Security review must cover the real implementation, not just a mocked happy path.
5. Closing/reopening the browser and restarting the backend preserve valid Telegram authorization and archived state while expiring old browser grants as specified.
6. Pause and resume one of two synthetic accounts without altering the other; disconnect one, exercise failed/retried revocation and a late login/capture result, and verify its archive remains readable to the owner.
7. Archive deletion requires a separate confirmation. Session/identity logs contain no raw tokens, Telegram credentials or private content.

## Limits and later work

This personal local-access model does not isolate people sharing an unlocked Windows profile or defend against compromise of the host, browser/extensions or the owning user. The browser authorization does not itself encrypt archive files. The [security decision](https://github.com/SapkaLabs/TeleVault/issues/8) selects Windows user-scoped protection for Telegram authorization and a private local archive directory without whole-archive application encryption. Stolen-disk/copy confidentiality depends on verified disk/destination encryption; a new PC or lost profile may require Telegram reauthorization while retaining recovered archive data. The [threat model](windows-mvp-threat-model.md) records planned checks and the bounded protocol evidence; loopback binding proves none of these controls by itself.

MCP and server/multi-user access remain deferred under the [MVP scope](https://github.com/SapkaLabs/TeleVault/issues/2). Future MCP clients need explicit workspace/operation authorization rather than inheriting a browser session or arbitrary owner access. Secrets are never resources; archive content is data, not instructions. Concrete transports, scopes and remote authentication are deliberately not selected for the MVP.

## Primary references

Checked 2026-11-12. These references support session/CSRF and later MCP review; the local launch design is TeleVault's selected direction, not a claim of an upstream-certified protocol.

- [OWASP Session Management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html): session credentials, expiration, exchange and exposure concerns.
- [OWASP CSRF Prevention](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html): origin checks and layered defenses.
- [RFC 6265, section 8.5](https://www.rfc-editor.org/rfc/rfc6265.html#section-8.5): cookie isolation does not follow port boundaries.
- [MCP authorization specification, 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization): later transport-specific authorization requirements.
- [MCP security best practices](https://modelcontextprotocol.io/specification/latest/basic/security_best_practices): future local-server, authorization and least-privilege considerations.
