# Threat model: TeleVault desktop security and recovery

The November 24 decision assigns folder permissions and offline relocation to the owner. Local administrator sign-in and recovery replace the native tab-approval protocol. The earlier gate descriptions below apply to their dated candidates. Current controls are described in [Local access](local-access.md) and [Storage](windows-mvp-storage.md).

Status: Windows MVP protection/recovery policy accepted. The [Windows access](https://github.com/SapkaLabs/TeleVault/pull/53) and [storage recovery](https://github.com/SapkaLabs/TeleVault/pull/55) records describe historical qualification. The overhaul flow controls below are design requirements awaiting their implementation gates.
Owner: TeleVault maintainers.
Date: 2026-11-12. Overhaul update: 2026-11-22.

Decision: [Choose threat boundaries, encryption and key recovery](https://github.com/SapkaLabs/TeleVault/issues/8). The human approved both proposed choices: protect Telegram secrets with Windows user-scoped protection, keep the archive in a private local folder without application-wide encryption, and allow fresh Telegram login after losing the Windows profile or moving PCs.

## 1. Scope

The Windows 11 x64 owner profile runs the local executable and browser UI for the MVP. Linux/macOS and the OpenID Connect flows below document later targets with separate verification. The access foundation models several application users and workspaces, each with independently connected Telegram accounts. Protect application sign-in and membership, archive and Telegram operations, persistent source authorization, local handoff and recovery. General remote sign-in, headless deployment, MCP, remote storage, full archive encryption, portable authorization and external processors have later delivery gates.

This is pre-implementation design evidence, not a penetration test or proof of working controls. No real sessions, account identifiers, private messages or machine security settings were read or changed.

## 2. Data flows and trust boundaries

```mermaid
flowchart LR
  User["Application user at local browser"]
  Caller["First launch or second local launch"]
  Foreign["Untrusted web page or local caller"]
  Telegram["Telegram service"]
  IdP["Later: configured OpenID Connect provider"]
  LinuxSecret["Later Linux: owner secret store"]
  MacSecret["Later macOS: owner Keychain"]
  subgraph Profile["Owning desktop OS profile"]
    direction TB
    Launcher["L: resident desktop host"]
    Browser["B: browser UI"]
    API["A: loopback Delivery and events"]
    Access["Access: verify sign-in and resolve principals"]
    Memberships[("Application users, memberships and grants")]
    Audit[("Scoped security audit")]
    Engine["E: Accounts, Archive, Work and Reader"]
    Archive[("D: scoped metadata, media, jobs and temporary files")]
    DPAPI["K/S: Windows current-user DPAPI and protected files"]
    Logs[("R: redacted operational records")]
    Launcher -->|"F07 native launch approval and one-use browser exchange"| Browser
    Browser -->|"authorized commands and reads"| API
    API -->|"F01 sign-in evidence or grant and requested workspace"| Access
    Access <-->|"F02 users, memberships, grants and revisions"| Memberships
    Access -->|"F03 scoped security audit event"| Audit
    Access -->|"F04 resolved principal and revocation"| Engine
    Engine -->|"durable records and verified bytes"| Archive
    Engine <-->|"F05 Windows session and registration protection"| DPAPI
    Engine -->|"non-secret status and failures"| Logs
  end
  User -->|"F08 application-user input and workspace selection"| Browser
  Caller <-->|"F06 Windows owner-only named pipe"| Launcher
  Engine -.->|"F09 later Linux session and registration protection"| LinuxSecret
  Caller -.->|"F10 later Linux owner-only socket"| Launcher
  Engine -.->|"F11 later macOS session and registration protection"| MacSecret
  Caller -.->|"F12 later macOS owner-only socket"| Launcher
  IdP -.->|"F13 later sign-in evidence"| Access
  Foreign -.->|"reject unauthorized or foreign-origin requests"| API
  Engine <-->|"library-managed source protocol and observations"| Telegram
  Archive -->|"consistent recovery copy without live authorization"| Restore["Owner-controlled recovery storage"]
  classDef boundary stroke:#a33,stroke-dasharray:5 5
  class Launcher,API,Access,Engine,DPAPI,Archive,Memberships,Audit,Logs boundary
```

Validate crossings at local IPC, browser/HTTP, Access and the membership/audit records, account runtime, Telegram, protected storage and recovery. The local processes share an OS profile. Each F-number identifies an overhaul flow traced into STRIDE and verification.

## 3. Protection and key custody

- Use Windows DPAPI in the **current-user** scope for persisted Telegram session and application-registration secrets on Windows. Do not use machine-wide protection, an embedded encryption password or a custom cipher/key hierarchy.
- Version the protected payload and bind its expected workspace/account identity inside the protected data. Validate identity and format after unprotection before use; swapping two accounts' protected records must not swap their ownership.
- Protect the actual selected client library's authorization persistence. Encrypting a configuration wrapper while leaving an SDK session database/auth key in plaintext does not satisfy the contract. The transport choice must demonstrate a compatible persistence adapter.
- Keep raw Telegram codes and 2FA passwords transient. Restrict decrypted authorization to the process paths that need it; no durable plaintext copies, URL parameters, fixtures, diagnostics or crash attachments. Memory-hardening claims require separate evidence.
- Store persistent data under a per-user private data directory, separate from the portable executable folder. Verify access permissions and chosen filesystem behavior; do not silently inherit broad access from a shared/external destination.
- Metadata, search content, media originals and permitted temporary files are **not application-encrypted** in the MVP. Windows profile permissions reduce ordinary cross-user access, but copied files remain readable without destination/disk encryption.
- All-media capture may retain active or unknown formats, but that is not permission to execute or render them as application content. Permit inline previews only for explicitly supported safe formats with backend-controlled response types and `X-Content-Type-Options: nosniff`. HTML, SVG, active documents and unknown/mislabeled formats are attachment-only unless a separately reviewed isolation design exists. Do not automatically open downloaded content or serve an archived document as same-origin executable HTML.
- Stolen/offline disk protection depends on verified Windows volume encryption and its independent recovery material. Do not assume encryption is enabled or turn it on/change recovery settings as part of TeleVault setup. If status is unknown, state the uncertainty.
- Windows owns DPAPI key custody. No TeleVault master password, exported live-session key or portable authorization recovery mechanism is required for the MVP. Windows/roaming/enterprise recovery behavior is not promised or overridden.
- Corrupt/unavailable protected authorization affects its account, requests a fresh supported login, and preserves existing archive data and provenance. Never silently recreate or discard the archive to recover access.
- Reauthorization replaces the obsolete protected authorization. Explicit disconnect follows the separate pending/revoked semantics; revocation is not claimed until confirmed. Older stored copies/backups are not cryptographically erased by deleting one local file.

### Candidate protection after the Windows MVP

Linux would use the [Secret Service](https://specifications.freedesktop.org/secret-service/latest/) in the owning desktop session to protect Telegram session and application-registration payloads, either through scoped secret items or an OS-custodied key for verified protected storage. Keep scope and provenance in the protected payload, with only nonsecret lookup attributes. A locked, missing or unavailable provider blocks affected source operations and preserves the archive. Qualify the actual desktop keyring, payload durability and owner separation. Use private native filesystem roots and reject unsafe ownership, links and read/write capabilities.

macOS would use the owning user's [Keychain](https://developer.apple.com/documentation/security/keychain-services) for scoped protected payloads or the key that protects them. Choose a local, non-synchronizing protection policy. A missing, locked or inaccessible Keychain fails closed and prompts recovery or new Telegram authorization. Qualify the signed app and ownership/access controls before supporting it. Both designs need approval and qualification when their platform enters delivery. [Post-MVP validation](../planning/staged-delivery.md#post-mvp-validation-work)

## 4. Browser and local handoff contract

Retain the [local access policy](local-access.md): legitimate OS-user launch, authenticated browser access, loopback-only listening and no separate TeleVault password. Resolve the workspace and Telegram account grants through Access. The finished desktop uses [a URL-free exchange](local-access.md#target-launch-credential-transport) with bounded, one-use proof; the Windows MVP fragment exchange is historical.

Require unpredictable one-use bootstrap authorization scoped to the intended backend instance, bounded validity, strict input parsing and replay rejection. Reject unauthorized API/media/event reads as well as writes. Bind to the intended socket before launching the browser; reopen an existing instance only through an owner-authorized local mechanism.

State-changing requests need explicit origin/CSRF defenses; do not rely on loopback, CORS, SameSite or cookie flags alone. Reject invalid Host/Origin/authority information and avoid public/LAN listeners. Session credentials must not become lasting URLs, persistent browser storage or logs.

The historical Windows [protocol prototype](https://github.com/SapkaLabs/TeleVault/blob/aab8f9af131e6edc1c6f55bd6a9ad38d101a6c2c/docs/prototypes/windows-browser-auth/README.md) exercised synthetic Windows IPC and Chromium access. On 2026-11-17 the human accepted reopening the executable after a tab refresh/closure or the 12-hour absolute access limit, with capture and Telegram authorization continuing. The [historical protocol direction](local-access.md#accepted-browser-behavior-and-selected-protocol-direction-2026-11-17) uses an owner-only named pipe, exclusive IPv4/IPv6 loopback listeners, per-instance random origin, one-use 60-second bootstrap and in-memory tab bearer. API/fetch-SSE and per-client worker-mediated media requests carry explicit authorization; no cookie-only or persistent-browser credential fallback is selected.

The [browser protocol release gates](local-access.md#browser-protocol-release-gates) remain mandatory. Run them on the final Windows package. Run their applicable equivalents when another desktop OS enters post-MVP qualification. Qualify actual default-browser launch and restoration, wrong-user/local peer cases, forced termination, resource bounds, durable replay and media admission. A failed required gate holds that platform's release.

### Windows 11 x64 verification

| Control | Verification |
| --- | --- |
| Current-user DPAPI for Telegram session and application registration | Round-trip the synthetic registration and actual WTelegram session payload, reopen the protected session in a fresh process, and reject corrupted or mismatched payloads. Copy a synthetic ciphertext to a second Windows user's context and verify that unprotect fails. |
| Owner-only local handoff | Verify the named pipe's protected single-owner DACL and first-instance lifetime. Exercise same-owner activation, including concurrent launches and a different profile argument, and denial for true second-user, alternate elevation and remote SMB clients. Both peers verify the Windows SID, session and elevation; the client requests Identification-level impersonation. |
| URL-free browser approval | Verify default-browser launch with no credential in the URL, approval bound to the entered tab's proof, rejection of copied links without approval and expired, cancelled or replayed proofs, and grant invalidation on Stop. The approval action exists in the trusted desktop, and the browser endpoints accept proof registration and exchange only. |

These checks run against the Windows Part 4 candidate. The framework prototype records native control and same-owner handoff checks. [Avalonia decision and prototype](../adr/0013-avalonia-desktop-host.md) · [Windows qualification scope](../adr/0009-windows-only-mvp-desktop-qualification.md)

### Candidate local handoffs after the Windows MVP

Linux would use a pathname Unix-domain socket under an owner-verified private [runtime directory](https://specifications.freedesktop.org/basedir/latest/#variables), with kernel peer credentials, an owning-session policy and fresh-instance verification. macOS would use a pathname Unix-domain socket in a verified owner-only directory with kernel peer identity and an owning-session check. Use bounded frames and deadlines, protect against stale, replaced or redirected endpoints, and refuse an unverified peer or endpoint. Keep archive writer locking separate. [Linux unix(7)](https://man7.org/linux/man-pages/man7/unix.7.html) · [Apple getpeereid(3)](https://developer.apple.com/library/archive/documentation/System/Conceptual/ManPages_iPhoneOS/man3/getpeereid.3.html)

Later non-local sign-in verifies the administrator-configured OpenID Connect issuer and subject and binds the result to a TeleVault application user. Validate the sign-in response before membership resolution, reject replay and use a response transport that keeps credentials out of URLs. Test the later provider before claiming remote sign-in. [Access decision](../adr/0010-application-users-and-client-grants.md) · [OpenID Form Post Response Mode](https://openid.net/specs/oauth-v2-form-post-response-mode-1_0.html)

## 5. STRIDE review

Likelihood and impact are qualitative planning judgments, not measured incident rates. Every diagram element is covered below; controls are requirements until the associated checks pass.

### Launcher and browser UI (L/B)

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| S/T/E | An unrelated listener or launcher call gains owner access | M/H | Mitigate: own socket first; authenticated local handoff; one-use instance-bound bootstrap; protocol experiment and negative tests |
| I | Bootstrap/session escapes through URL, history, logs or another loopback port | M/H | Mitigate: avoid lasting URL/storage credentials; test actual transport and leakage paths; no authorization bypass |
| D | Repeated launches or browser requests exhaust local resources | M/M | Mitigate: one active owner instance per data directory, bounded inputs/queues and visible failure; values chosen with job/API contracts |
| R | Owner denies a destructive action or a forged page triggers it | M/H | Mitigate: explicit delete confirmation, CSRF controls and redacted action records; accept no forensic non-repudiation against a compromised owner profile |

### Loopback API and delivery (A)

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| S/T/E | Foreign origin, guessed workspace/blob ID or stale browser grant bypasses ownership | M/H | Mitigate: shared server-side principal/workspace authorization on each supported read/command and live delivery; exact authority/origin checks |
| I/E | Private content escapes or an archived HTML/SVG attachment executes as the authorized UI | M/H | Mitigate: constrained CORS/cache rules, escaped text, safe preview allowlist, authoritative media types plus nosniff, and attachment-only active/unknown formats; no automatic execution |
| D | Slow readers or oversized work requests consume unbounded memory | M/H | Mitigate: bounded streaming, queues and payloads; explicit replay/resync under the jobs/event contract |
| R | Sensitive operations cannot be distinguished from routine reads | M/M | Mitigate: minimal redacted command/outcome records; local records are not tamper-proof against the owner |

### Account/archive engine and Telegram boundary (E/Telegram)

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| S/T/E | Account/session swap or late completion reactivates a disconnected account | M/H | Mitigate: protected payload identity binding, independent account lifecycle and checked ownership/control state before publication |
| I | SDK persistence, reconnect errors or transient login values expose authorization | M/H | Mitigate: inspect actual selected client persistence; protect every durable auth path; no raw codes/passwords in persistence/logs |
| D | Source loss, malformed observations, retry storms or large media stall capture | M/H | Mitigate: boundary parsing, bounded retries/work, per-account backoff and incomplete/source-unavailable states; archive/jobs decisions define details |
| R | Revocation, source coverage or archive completeness is overstated | M/H | Mitigate: explicit pending/failed disconnect and observable gap/availability state; no exactly-once or unobserved-history guarantee |

### Archive, temporary files and recovery copies (D/Restore)

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| I/E | Another local user, stolen disk or copied backup exposes content | M/H | Mitigate ordinary cross-user access with verified private-directory permissions; accept no application encryption for this MVP; rely on independently verified disk/destination encryption for offline confidentiality |
| T/S | Unsafe names/paths, references or a restored data set impersonate a different workspace | M/H | Mitigate: generated storage keys, path/root validation and owned reference checks; verify restored format and recorded workspace/account identities |
| D/T | Crash, full disk or partial recovery publishes incomplete media or destroys usable archive data | M/H | Mitigate: verified publication, persistent incomplete-work state and consistent recovery procedure; storage/jobs decisions retain implementation details |
| R | Copying old data appears to prove a current complete backup | M/M | Mitigate: explicit snapshot/recovery provenance and verification in the recovery plan; replication or a stale copy is not proof of backup |

### DPAPI and protected authorization store (K/S)

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| S/I/E | Machine-wide protection or a weak custom key permits unauthorized decryption | L/H | Avoid those choices; use current-user DPAPI and verify user-context behavior with synthetic secrets |
| T | Corruption, incompatible payload or cross-account ciphertext substitution is accepted | M/H | Mitigate: authenticated DPAPI result plus payload version/identity validation; fail closed for that account |
| D | Windows-profile/key loss makes old authorization unusable | M/M | Accept fresh Telegram login, preserve the archive and stable account provenance; no portable-session export promise |
| R | A local key operation is falsely treated as proof against host compromise | M/H | Accept the OS/profile trust boundary explicitly; no protection claim against administrator, compromised owning user, browser or kernel |

### Operational records (R)

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| I | Logs or diagnostics contain sessions, codes, messages or live tokens | M/H | Mitigate: log non-secret event category/outcome and synthetic fixtures only; automated redaction checks before release |
| S/T/E/R | Host owner edits status/history or impersonates the process | M/H | Accept no tamper-proof audit or non-repudiation against host compromise; enforce application authorization for supported commands |
| D | Logging consumes the archive volume | M/M | Mitigate: bounded retention/output; storage pressure must not cause unbounded retries or silent archive destruction |

### Overhaul flow review

| STRIDE | Threat | Likelihood / impact | Response |
| --- | --- | --- | --- |
| S/E · F01 | A forged, replayed or stale sign-in/grant claims another application user or workspace | M/H | Verify sign-in evidence and exact instance, origin, subject and expiry. Resolve membership independently of request selectors. Reject invalid evidence before granting protected access. |
| T/E/I · F02 | A membership edit escalates permissions or leaks a foreign account | M/H | Check grant-management authority and expected membership revision. Use tenant-scoped keys and intersect current grants. Reject conflicting updates and grant escalation without authorized administration. |
| R/T/I · F03 | A privilege change is obscured or audit exposes archive content | M/H | Write a scoped actor/target/action/outcome and revision atomically with the change. Use a protected audit read operation and keep secrets or content out of the entry. |
| E/I · F04 | A stale principal delivers search results, events or media after revocation or crosses account scope | M/H | Admission checks target scope and grant revision. Cancel active streams and recheck every bounded delivery. Serialize revocation with final command admission. |
| T/I/D · F05 | An OS profile, corrupt secret or swapped scope opens the wrong Windows secret or blocks runtime recovery | M/H | Use DPAPI current-user, private paths and authenticated payload scope/version. Reject mismatches and enable fresh sign-in for the affected scope without resetting archive data. |
| S/T/E/D · F06 | A wrong user, elevated or remote caller, fake resident or connection flood gains desktop actions | M/H | Authenticate both pipe peers against owner SID/session/elevation, verify first-instance/DACL ownership, reject remote clients and cap commands, concurrency and deadlines. |
| S/I/E · F07 | Restored or copied URLs, another tab or a stale local instance receives a browser grant | M/H | Keep URLs credential-free and bind the one-use proof and native approval to the intended tab, live instance, exact origin and expiry. Reject replay and retire stale origins. |
| S/I/E · F08 | A shared or restored browser tab silently keeps the previous user's workspace access | M/H | Resolve each access context from the current sign-in, avoid persistent grants, reauthorize workspace selection and discard old scoped state on sign-out or revocation. |
| T/I/D · F09 | Linux keyring item substitution, unavailable/unlocked store configuration or wrong desktop user leaks credentials or stalls capture | M/H | Verify scope on read, permit only the qualified owner keyring and fail closed on lock/unavailability or identity mismatch. Keep scoped archive reading available. |
| S/T/E/D · F10 | Linux socket impersonation across users/sessions, replaced paths or flooding triggers resident actions | M/H | Require a private runtime directory, authenticated peer identity and continued instance ownership. Use bounded frames and verify cleanup/restart before accepting a replacement. |
| T/I/D · F11 | A wrong macOS user, sync setting or restored/locked Keychain exposes or substitutes Telegram authorization | M/H | Require owner-bound Keychain with chosen local-only custody, purpose/scoped payload checks and visible fail-closed recovery. |
| S/T/E/D · F12 | A spoofed macOS owner socket, other user/session or stale endpoint delivers lifecycle commands | M/H | Verify directory ownership and peer credentials in both directions, check owning session and enforce frame/deadline limits. |
| S/T/E/I · F13 | A foreign issuer, replayed or leaked response or untrusted claims gain workspace rights | M/H | Use a configured OpenID Connect issuer, validate the callback and verified subject, bind to a TeleVault user and perform separate membership/grant checks. Keep authentication credentials out of URLs and logs. |

Abuse cases: a malicious page tries to control an already-running archive; a local service attempts to receive its browser credential; a pending disconnect completes a stale login; a restored archive is mistaken for another account; and a copied unencrypted archive is presented as confidential. The controls/checks above address each without claiming protection from a compromised owning OS profile.

## 6. Recovery and later-stage boundaries

For a new PC or lost Windows profile: recover a consistent supported archive copy, preserve its workspace/account provenance, establish the new local owner access context and perform a fresh Telegram login. A revoked/unavailable Telegram session does not delete retained messages/media. Reconnecting must map authorization explicitly to the recorded account rather than merge histories by chat title or guessed identity.

Fresh login is not proof that the previous installation's Telegram session was revoked. Loss/recovery instructions must distinguish reconnecting from revoking an old session through Telegram's session management, subject to Telegram's current restrictions. Do not automatically revoke unrelated devices or claim a failed/restricted revocation succeeded.

The supported recovery procedure excludes live authorization and browser grants. Restored `connected` flags, queued source jobs, callback references and pending revocation actions are historical data, not permission to resume source work. Keep recovered accounts/source work disabled until fresh Telegram identity is verified against the recorded account and a new authorization generation is established; quarantine old-generation control actions so they cannot revoke or reactivate the new session. Identity mismatch must preserve separate history and require explicit correction. Verify the recovered directory's ownership/permissions before opening it. This recovery reset is distinct from an ordinary restart in the same valid owner context.

No portable live Telegram session export, key escrow service or archive-encryption recovery password is introduced. The fuller export/backup/restore decision remains a later stage; the MVP still needs a documented consistent local recovery check for the archive it claims to retain.

Server/remote blob encryption, search/index exposure, provider-egress controls, key rotation/custody and cross-host recovery require a later-specific decision before those features ship. Application-user membership and revocation are in the overhaul foundation. Later sign-in and MCP client grants are covered by [#19](https://github.com/SapkaLabs/TeleVault/issues/19).

## 7. Verification and review

Rows without a flow ID retain the November 12 design review context. F-numbered checks apply to the overhaul and must be reported on the candidate at their named gate. See the [final qualification](../planning/staged-delivery.md#final-overhaul-qualification).

| Control/check | Owner | Gate | State |
| --- | --- | --- | --- |
| Bootstrap/session/IPC protocol candidate resists foreign origins, unrelated listeners/ports, replay and leakage; covers media ranges/events | Protocol prototype and application implementer | Select before freezing MVP delivery interfaces; pass again in the real MVP | Pending |
| Current-user DPAPI protects synthetic account authorization; plaintext SDK session paths absent; corruption/wrong identity/profile failure preserves archive | Account implementer | Before supported account persistence | Pending |
| Data/temporary-file permissions, path containment, private-content response handling and secret-free diagnostics | Storage/API implementers | Before Windows MVP acceptance | Pending |
| Synthetic HTML/SVG and mislabeled attachments cannot execute as the authenticated application or invoke archive commands; downloads retain bytes without automatic opening | Browser/API implementers | Before media viewing in the Windows MVP | Pending |
| Account pause/disconnect/retry plus restart/crash/full-disk recovery preserve committed data and distinguish incomplete work | Account/archive/jobs implementers | Before Windows MVP acceptance | Pending |
| Restore under a fresh owner context with hostile/stale connected/job/revocation state; verify permissions, keep source work disabled, and reconnect only after matching identity/new authorization generation | Archive/storage implementers | Before claiming local recovery | Pending |
| Independent adversarial design pass | Separate reviewer; corrections by primary agent | Before closing this planning decision | Completed; two material gaps addressed in the design, no runtime verification |
| Future server/remote/provider encryption and recoverable key custody | Later security decision owner | Before delivering those deferred features | Deferred |
| F01 · Reject synthetic forged/expired grant and authenticate approved local launcher; switching workspaces requires membership and fresh scoped admission. Future sign-in repeats invalid subject/issuer/replay cases. | Access and Delivery implementers | Parts 2–5 local; before any later remote sign-in claim | Planned |
| F02 · Exercise two users and workspaces, overlapping accounts, denied cross-scope/role change and rejected stale grant edit. | Access and Data implementers | Parts 2–3 and Part 5, A03 | Planned |
| F03 · Record successful privileged change and verify rollback semantics, authorized audit read, actor/target/revision and absence of content or credentials. | Access and Data implementers | Part 3 and Part 5, A03/R19 | Planned |
| F04 · Revoke membership/grant during a queued command, SSE, search and slow range. Verify uniform missing/foreign behavior and deny subsequent admission in both workspaces. | Access, Reader and Delivery implementers | Parts 2–5, A03/A05 and browser gates | Planned |
| F05 · Protect synthetic registration and actual client session persistence. Under another profile, locked/unavailable protection, corruption or swapped scope, deny source work and preserve the archive. Compare wrong-profile recovery with an ordinary restart. | Windows Platform and Accounts implementers | Part 4 and Part 5, Windows custody gate | Planned |
| F06 · Relaunch the package from the same OS owner and confirm resident activation. Reject second user, wrong session/elevation, remote and mismatched peer; observe bounded refusal and stale-instance recovery. | Windows Platform and Desktop implementers | Part 4 and Part 5, browser gates 1–3 | Planned |
| F07 · Run packaged default-browser launch and reload/restore. Inspect launched URLs, local logs and browser storage for synthetic credentials; reject a copied URL, wrong tab, expired/replayed proof, revoked grant and forced-exit reuse. | Desktop and Delivery implementers | Part 4 and Part 5, browser gates 1–2 | Planned |
| F08 · Select another authorized workspace, then revoke the prior grant or sign out. Confirm caches, active requests and restoration cannot retain the old user's scoped access. | Delivery and Access implementers | Part 5, A03 and browser gates | Planned |
| F09 · Check Linux session and registration restoration with synthetic secrets, wrong user, swapped scope, locked store and missing provider. Verify no plaintext fallback and preserved archive. | Linux Platform and Accounts implementers | Post-MVP, before Linux desktop support | Deferred |
| F10 · Run Linux second-launch activation, wrong peer/session, stale socket, unsafe runtime directory, forced exit and bounded refusal in a full desktop session. | Linux Platform and Desktop implementers | Post-MVP, Linux equivalents of browser gates 1–3 | Deferred |
| F11 · Check macOS session and registration restoration with synthetic secrets, wrong user/access group, locked or absent Keychain, swapped payload and secure recovery. | macOS Platform and Accounts implementers | Post-MVP, before macOS desktop support | Deferred |
| F12 · Run macOS second-launch activation and refuse foreign peers, replaced sockets and wrong sessions. Verify deadline, bounded requests and crash/restart handling. | macOS Platform and Desktop implementers | Post-MVP, macOS equivalents of browser gates 1–3 | Deferred |
| F13 · Qualify selected OpenID Connect provider with synthetic issuer/subject and failure cases. Reject wrong issuer/audience, stale/replayed/altered response and unauthorized membership. Verify no credentials in URLs or diagnostics. | Access and later identity-provider implementers | Before enabling non-local sign-in under #19 | Deferred |

Traceability: R02/R04–R08/R10/R15/R17–R19 and applicable A01/A02/A03/A05/A06/A09/A11. R03/R11–R13/R21 retain staged decisions; they do not justify claims that remote security, transcoding or complete export/restore already work.

The independent reviewer identified active-attachment same-origin execution and implicit authority in restored jobs/account flags as material gaps. This revision adds explicit controls and acceptance observations for both. The primary agent applied those corrections; this records a reviewed and revised design, not a second review or a passing security test.

## 8. Primary evidence

Inspected 2026-11-12. No source statement is treated as tested TeleVault behavior.

- [Microsoft CryptProtectData](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata): current-user protection versus the machine-wide flag, integrity protection and typical profile/computer recovery limits. Enterprise/roaming behavior is not an application portability guarantee.
- [Microsoft BitLocker overview](https://learn.microsoft.com/en-us/windows/security/operating-system-security/data-protection/bitlocker/): volume-level offline data protection; no claim that it is enabled on a particular machine.
- [OWASP Session Management](https://cheatsheetseries.owasp.org/cheatsheets/Session_Management_Cheat_Sheet.html) and [CSRF Prevention](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html): input to the browser-control requirements.
- [RFC 6265, section 8.5](https://www.rfc-editor.org/rfc/rfc6265.html#section-8.5): HTTP cookies do not supply port isolation.
- [Telegram session revocation](https://core.telegram.org/method/account.resetAuthorization): revocation targets a particular authorization and may be restricted; a new login is a different operation.


## 9. Follow-up decision ownership

The concrete protocol question lives in [Prototype Windows browser authorization and local handoff](https://github.com/SapkaLabs/TeleVault/issues/20), a required predecessor of the MVP interface and delivery decisions. Later server/remote encryption, recovery and processor-egress choices live in [Choose later server encryption, key recovery and provider egress](https://github.com/SapkaLabs/TeleVault/issues/21); those remain outside the local MVP gate.
