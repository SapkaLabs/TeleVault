# Windows MVP access and Telegram-account ownership

Status: access policy resolved on 2026-11-12 in [Choose workspace access, Telegram ownership and MCP permissions](https://github.com/SapkaLabs/TeleVault/issues/7). Protocol safeguards and checks below are derived design requirements, not implemented or tested controls. The human delegated the simplest approach that preserves security and approved the account-control meanings.

## Identity and access boundary

The MVP has one local application-user principal, acting as owner of one workspace, with multiple independently connected Telegram accounts. Trust the launching Windows profile; do not introduce another TeleVault password or an external identity provider for this local workflow.

The owner can administer and view that workspace's accounts and archive. Preserve explicit workspace and account ownership in metadata, sessions, jobs, blobs, queries and browser events. Resolve the principal and allowed workspace on the server; a supplied workspace ID or possession of a blob identifier is not authorization. Use shared application authorization for supported commands and reads, including media and event delivery.

The initial UI has no account sharing, workspace transfer or multi-user administration. Later workspace memberships and MCP grants remain separate decisions; they must use the same authorization seam.

## Launch and browser-session lifecycle

- Bind the backend to loopback only. Own the listening socket before opening the browser; a port collision must not redirect the user to an unrelated local listener.
- A legitimate local launch creates a cryptographically random, short-lived, one-use bootstrap authorization for the intended application instance. Exchange it for an authenticated browser session. A page merely visiting the listening address cannot obtain owner access.
- Do not place lasting session credentials in URLs, persistent browser storage or logs. The final bootstrap handoff must minimize and clear transient exposure; raw Telegram authorization, codes and 2FA secrets never enter launch URLs.
- Authenticate protected HTTP, media and browser-event requests. Check exact intended Host/Origin boundaries, prohibit broad credentialed CORS, apply CSRF protection to state-changing commands and keep GET/HEAD free of command side effects. Treat archived text and media as untrusted data: active/unknown documents are attachment-only without a separately reviewed isolation design; permitted previews require authoritative response types and nosniff. Capturing every media format does not authorize same-origin script execution or automatic opening.
- Reject replayed/expired bootstrap authorization and invalid/revoked sessions. A browser session is bounded by the running backend instance and can be explicitly revoked; quitting or restarting that instance invalidates its browser grants.
- Closing a browser tab does not stop capture or revoke persistent Telegram authorization. Reopening through the executable can establish browser access again while retaining the running archive state.
- When an instance is already running, reopening the UI must use an owner-authorized local handoff. Do not add an unauthenticated HTTP endpoint that hands out a fresh owner token.
- Failure to establish an authorized browser session must fail closed; no password-free mode may disable authorization as a fallback.

The exact transport/middleware, bootstrap expiry, protected local handoff, cookie/header handling and idle/absolute timeout policy must be chosen and exercised by the bounded protocol experiment required in the [MVP threat model](windows-mvp-threat-model.md#4-browser-and-local-handoff-contract), then reflected in delivery contracts. In particular, cookie/SameSite behavior must not be assumed to isolate different loopback ports or local services. A successful automatic launch alone is not security evidence.

## Account controls

- **Pause capture:** suspend that account's capture while retaining its Telegram authorization, selections, archived content and recoverable work position. Resume must not require another Telegram login unless Telegram has separately revoked the session.
- **Disconnect account:** stop its source work immediately and log out/revoke the Telegram session belonging to TeleVault. Retain existing archived text/media and their account provenance. Other connected accounts and other Telegram devices' sessions are unaffected by this command.
- **Disconnect pending:** if revocation cannot be confirmed, show a pending/failed result and prohibit capture using that authorization. Retry the revocation through a restricted path; do not report successful remote logout merely because local work stopped. Protected persistence and cancellation/retry details belong to the account/security/job contracts.
- **Disconnected:** the TeleVault Telegram session has been revoked or is confirmed already invalid, and the corresponding usable local authorization has been removed. Reconnecting requires a fresh supported authorization flow; archive retention does not depend on remaining logged in.
- **Delete archive:** a separate, explicitly confirmed content-removal action. Pause, disconnect, application logout and executable shutdown do not imply archive deletion. Exact deletion/retention behavior, if exposed in the MVP, belongs to the [policy decision](https://github.com/SapkaLabs/TeleVault/issues/10).

Before asynchronous capture/login results can publish, respect the current account control state. Late completion after cancellation or disconnect cannot silently reactivate the account. The transport and durable-work contracts define the enforcement mechanism.

## Evidence required before claiming the controls work

These are proposed acceptance checks under R05–R08/R18/R19 and applicable A01/A02/A03/A05; no application exists yet.

1. Fresh executable launch opens the owner UI; a second launch safely reopens it. An unrelated occupied port cannot receive a bootstrap grant.
2. Bare-address, unauthenticated, expired, replayed and old-instance access cannot read content, media or events or execute commands.
3. A synthetic foreign web origin, hostile Host header, forged workspace/blob ID and another synthetic workspace's resources are rejected. Test state-changing requests with missing/null/untrusted origin information and invalid CSRF proof.
4. Validate the chosen credential transport against cross-port loopback services, browser history/referrer exposure, storage/log leakage and the supported browser behavior. Security review must cover the real implementation, not just a mocked happy path.
5. Closing/reopening the browser and restarting the backend preserve valid Telegram authorization and archived state while expiring old browser grants as specified.
6. Pause and resume one of two synthetic accounts without altering the other; disconnect one, exercise failed/retried revocation and a late login/capture result, and verify its archive remains readable to the owner.
7. Archive deletion requires a separate confirmation. Session/identity logs contain no raw tokens, Telegram credentials or private content.

## Limits and later work

This personal local-access model does not isolate people sharing an unlocked Windows profile or defend against compromise of the host, browser/extensions or the owning user. The browser authorization does not itself encrypt archive files. The [security decision](https://github.com/SapkaLabs/TeleVault/issues/8) selects Windows user-scoped protection for Telegram authorization and a private local archive directory without whole-archive application encryption. Stolen-disk/copy confidentiality depends on verified disk/destination encryption; a new PC or lost profile may require Telegram reauthorization while retaining recovered archive data. The [threat model](windows-mvp-threat-model.md) records planned checks and the still-required protocol experiment; loopback binding proves none of these controls by itself.

MCP and server/multi-user access remain deferred under the [MVP scope](https://github.com/SapkaLabs/TeleVault/issues/2). Future MCP clients need explicit workspace/operation authorization rather than inheriting a browser session or arbitrary owner access. Secrets are never resources; archive content is data, not instructions. Concrete transports, scopes and remote authentication are deliberately not selected for the MVP.

## Primary references

Checked 2026-11-12. These references support session/CSRF and later MCP review; the local launch design is TeleVault's selected direction, not a claim of an upstream-certified protocol.

- [OWASP Session Management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html): session credentials, expiration, exchange and exposure concerns.
- [OWASP CSRF Prevention](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html): origin checks and layered defenses.
- [RFC 6265, section 8.5](https://www.rfc-editor.org/rfc/rfc6265.html#section-8.5): cookie isolation does not follow port boundaries.
- [MCP authorization specification, 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization): later transport-specific authorization requirements.
- [MCP security best practices](https://modelcontextprotocol.io/specification/latest/basic/security_best_practices): future local-server, authorization and least-privilege considerations.

