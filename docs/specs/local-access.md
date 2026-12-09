# Windows MVP access and Telegram-account ownership

On 2026-11-24 the owner selected one local administrator with a password, first-run setup and recovery codes. This is the current desktop access contract. [Baseline decisions](baseline.md#local-desktop-decisions-2026-11-24)

## Identity and access boundary

The administrator signs into the local workspace. The existing Access module resolves the application user, workspace membership, permitted operations and Telegram account grants for each request. The password and recovery-code verifiers live in SQLite. Telegram credentials are separate and remain protected by current-user DPAPI.

## Launch and browser-session lifecycle

The worker reserves IPv4 and IPv6 loopback listeners and checks the Host and request Origin. On first launch the desktop opens the setup page carrying a random setup token in the URL fragment. The page sends it in a same-origin setup request. A successful setup creates the password verifier, displays eight recovery codes and clears the fragment. Subsequent launches open the sign-in page. Anyone with the password can sign in from that local browser.

The Viewer and MCP share the configured loopback address. The default is `http://televault.localhost:50905`. Desktop Settings saves the hostname and port in the archive's configuration. The worker binds that port on each start and reports a conflict if the port is unavailable. [Local address settings](../implementation/dotnet11-development-build.md#configure-the-local-address)

To install the Viewer, select **Set up browser installation** in Desktop Settings and approve its local certificate for the current Windows user. The worker restarts with HTTPS on the configured address and opens it for browser installation. The certificate is valid for the configured hostname, and Windows user-scoped protection covers its private key. Run setup again to renew the certificate or enroll a new hostname.

A successful sign-in issues an in-memory bearer grant for that tab for up to 12 hours. Refreshing the page requires signing in again. Lock tab revokes its grant. Stopping the worker closes all grants and streams. Closing the browser leaves capture running. The application validates membership and account scope for archive operations, media and events.

A recovery code sets a new administrator password, revokes prior grants and replaces every old recovery code. Profile also permits an authenticated owner to replace the set. Each new set appears once. The database retains only the password hash and code hashes.

## Accepted browser behavior and selected protocol direction (2026-11-17)

The [November 17 protocol and prototype evidence](https://github.com/SapkaLabs/TeleVault/blob/ad2ae434ed550814181649076eb9baf1919f6ba2/docs/specs/local-access.md#accepted-browser-behavior-and-selected-protocol-direction-2026-11-17) apply to the earlier desktop approval flow.

## Target launch credential transport

Only initial administrator setup uses the desktop fragment. Passwords and recovery codes travel in bounded same-origin JSON request bodies. Subsequent requests send the bearer in the Authorization header.

## Browser protocol release gates

The [historical six-gate checklist](https://github.com/SapkaLabs/TeleVault/blob/ad2ae434ed550814181649076eb9baf1919f6ba2/docs/specs/local-access.md#browser-protocol-release-gates) describes the previous release. The current administrator flow uses focused unit checks for first setup, sign-in, recovery, rotation and revocation. Existing loopback, scope and stream controls continue to apply.

## Account controls

- **Pause capture:** suspend that account's capture while retaining its Telegram authorization, selections, archived content and recoverable work position. Resume must not require another Telegram login unless Telegram has separately revoked the session.
- **Disconnect account:** stop its source work immediately and log out/revoke the Telegram session belonging to TeleVault. Retain existing archived text/media and their account provenance. Other connected accounts and other Telegram devices' sessions are unaffected by this command.
- **Disconnect pending:** if revocation cannot be confirmed, show a pending/failed result and prohibit capture using that authorization. Retry the revocation through a restricted path; do not report successful remote logout merely because local work stopped. Protected persistence and cancellation/retry details belong to the account/security/job contracts.
- **Disconnected:** the TeleVault Telegram session has been revoked or is confirmed already invalid, and the corresponding usable local authorization has been removed. Reconnecting requires a fresh supported authorization flow; archive retention does not depend on remaining logged in.
- **Delete archive:** the local owner can erase a disconnected account’s captured history and managed files from Configuration → Telegram accounts by typing its account name. The disconnected account remains available to reconnect after file cleanup. An active export for that account must finish before deletion. Uncollected files stay queued for retry. Prior exports and backups held outside the archive are separate copies. [Account settings](https://github.com/SapkaLabs/TeleVault/issues/118)

Before asynchronous capture/login results can publish, respect the current account control state. Late completion after cancellation or disconnect cannot silently reactivate the account. The transport and durable-work contracts define the enforcement mechanism.

## Evidence required before claiming the controls work

These checks cover R05–R08/R18/R19 and A01/A02/A03/A05. See the [reviewed Windows implementation and evidence](baseline.md#windows-implementation-status).

1. First launch offers administrator setup. An initialized archive requires sign-in.
2. Unauthenticated, expired and revoked grants cannot read content, media or events or execute commands.
3. Verify Host, Origin, workspace, account and media scope checks with synthetic data.
4. Recovery invalidates the previous password, recovery set and browser grants.
5. Closing the browser and restarting the worker preserve the administrator password and valid Telegram authorization.
6. Pause and resume one of two synthetic accounts without altering the other; disconnect one, exercise failed/retried revocation and a late login/capture result, and verify its archive remains readable to the owner.
7. Archive deletion requires a separate confirmation. Session/identity logs contain no raw tokens, Telegram credentials or private content.

## Limits and later work

This personal local-access model does not isolate people sharing an unlocked Windows profile or defend against compromise of the host, browser/extensions or the owning user. The browser authorization does not itself encrypt archive files. The [security decision](https://github.com/SapkaLabs/TeleVault/issues/8) selects Windows user-scoped protection for Telegram authorization and user-managed local folder permissions. Stolen-disk/copy confidentiality depends on verified disk/destination encryption; a new PC or lost profile may require Telegram reauthorization while retaining recovered archive data. The [threat model](windows-mvp-threat-model.md) records planned checks and the bounded protocol evidence; loopback binding proves none of these controls by itself.

MCP and server/multi-user access remain deferred under the [MVP scope](https://github.com/SapkaLabs/TeleVault/issues/2). Future MCP clients need explicit workspace/operation authorization rather than inheriting a browser session or arbitrary owner access. Secrets are never resources; archive content is data, not instructions. Concrete transports, scopes and remote authentication are deliberately not selected for the MVP.

## Primary references

Checked 2026-11-12. These references support session/CSRF and later MCP review; the local launch design is TeleVault's selected direction, not a claim of an upstream-certified protocol.

- [OWASP Session Management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html): session credentials, expiration, exchange and exposure concerns.
- [OWASP CSRF Prevention](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html): origin checks and layered defenses.
- [RFC 6265, section 8.5](https://www.rfc-editor.org/rfc/rfc6265.html#section-8.5): cookie isolation does not follow port boundaries.
- [MCP authorization specification, 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization): later transport-specific authorization requirements.
- [MCP security best practices](https://modelcontextprotocol.io/specification/latest/basic/security_best_practices): future local-server, authorization and least-privilege considerations.
