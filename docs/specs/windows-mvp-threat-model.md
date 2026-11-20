# Threat model: Windows MVP security and recovery

Status: user-approved protection/recovery policy; the [Windows access](https://github.com/SapkaLabs/TeleVault/pull/53) and [storage recovery](https://github.com/SapkaLabs/TeleVault/pull/55) records document checks on their respective candidates. Independent adversarial design review completed; attachment-rendering and restored-authorization gaps were incorporated by the primary agent.
Owner: TeleVault maintainers.
Date: 2026-11-12.

Decision: [Choose threat boundaries, encryption and key recovery](https://github.com/SapkaLabs/TeleVault/issues/8). The human approved both proposed choices: protect Telegram secrets with Windows user-scoped protection, keep the archive in a private local folder without application-wide encryption, and allow fresh Telegram login after losing the Windows profile or moving PCs.

## 1. Scope

One Windows profile runs a local executable and browser UI for one workspace with multiple Telegram accounts. Protect supported browser/account operations, durable Telegram authorization and local archive handling. Full archive encryption, portable Telegram authorization, server/remote storage, external processors and multi-user/MCP access are later stages.

This is pre-implementation design evidence, not a penetration test or proof of working controls. No real sessions, account identifiers, private messages or machine security settings were read or changed.

## 2. Data flows and trust boundaries

```mermaid
flowchart LR
  Owner["Local owner"]
  Foreign["Untrusted web page or local caller"]
  Telegram["Telegram service"]
  subgraph Profile["Owning Windows profile"]
    direction TB
    Launcher["L: executable and local handoff"]
    Browser["B: browser UI"]
    API["A: loopback API and event delivery"]
    Engine["E: account and archive engine"]
    Archive[("D: metadata, media, jobs and temporary files")]
    Secrets[("S: protected account authorization")]
    DPAPI["K: Windows user-scoped DPAPI"]
    Logs[("R: redacted operational records")]
    Launcher -->|"one-use browser bootstrap"| Browser
    Launcher -->|"owner-authorized instance handoff"| API
    Browser -->|"authorized commands and reads"| API
    API -->|"principal, workspace and account context"| Engine
    Engine -->|"durable records and verified bytes"| Archive
    Engine -->|"protect or unprotect authorization"| DPAPI
    DPAPI -->|"protected bytes only"| Secrets
    Engine -->|"non-secret status and failures"| Logs
  end
  Owner -->|"start or reopen"| Launcher
  Foreign -.->|"reject unauthorized or foreign-origin requests"| API
  Engine <-->|"library-managed source protocol and observations"| Telegram
  Archive -->|"consistent recovery copy; no live authorization export"| Restore["Owner-controlled recovery storage"]
  classDef boundary stroke:#a33,stroke-dasharray:5 5
  class Launcher,API,Engine,DPAPI,Archive,Secrets,Logs boundary
```

Validate crossings at the launcher/IPC, browser/API, Telegram, filesystem, DPAPI and recovery boundaries. The processes share one OS profile; the diagram does not imply containers, extra services or independent cryptographic isolation.

## 3. Protection and key custody

- Use Windows DPAPI in the **current-user** scope for every persisted Telegram authorization secret. Do not use machine-wide protection, an embedded encryption password or a custom cipher/key hierarchy.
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

## 4. Browser and local handoff contract

Retain the [selected local access policy](local-access.md): one legitimate launch, authenticated browser access, loopback-only listening and no separate TeleVault password.

Require unpredictable one-use bootstrap authorization scoped to the intended backend instance, bounded validity, strict input parsing and replay rejection. Reject unauthorized API/media/event reads as well as writes. Bind to the intended socket before launching the browser; reopen an existing instance only through an owner-authorized local mechanism.

State-changing requests need explicit origin/CSRF defenses; do not rely on loopback, CORS, SameSite or cookie flags alone. Reject invalid Host/Origin/authority information and avoid public/LAN listeners. Session credentials must not become lasting URLs, persistent browser storage or logs.

A focused [protocol prototype](https://github.com/SapkaLabs/TeleVault/blob/aab8f9af131e6edc1c6f55bd6a9ad38d101a6c2c/docs/prototypes/windows-browser-auth/README.md) exercised synthetic Windows IPC and Chromium access. On 2026-11-17 the human accepted reopening the executable after a tab refresh/closure or the 12-hour absolute access limit, with capture and Telegram authorization continuing. The [selected protocol direction](local-access.md#accepted-browser-behavior-and-selected-protocol-direction-2026-11-17) uses an owner-only named pipe, exclusive IPv4/IPv6 loopback listeners, per-instance random origin, one-use 60-second bootstrap and in-memory tab bearer. API/fetch-SSE and per-client worker-mediated media requests carry explicit authorization; no cookie-only or persistent-browser credential fallback is selected.

The [browser protocol release gates](local-access.md#browser-protocol-release-gates) remain mandatory: actual default-browser/executable launch and restoration, supported browser/host behavior, stronger Windows-user/remote-client cases, forced worker termination, full network/resource bounds, durable snapshot/replay and production media/HTTP handling. The experiment's in-memory events and restricted-token check do not prove these. User approval selects behavior, not completed implementation/security evidence. If a required gate fails, revise the mechanism rather than disabling authentication.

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

Abuse cases: a malicious page tries to control an already-running archive; a local service attempts to receive its browser credential; a pending disconnect completes a stale login; a restored archive is mistaken for another account; and a copied unencrypted archive is presented as confidential. The controls/checks above address each without claiming protection from a compromised owning OS profile.

## 6. Recovery and later-stage boundaries

For a new PC or lost Windows profile: recover a consistent supported archive copy, preserve its workspace/account provenance, establish the new local owner access context and perform a fresh Telegram login. A revoked/unavailable Telegram session does not delete retained messages/media. Reconnecting must map authorization explicitly to the recorded account rather than merge histories by chat title or guessed identity.

Fresh login is not proof that the previous installation's Telegram session was revoked. Loss/recovery instructions must distinguish reconnecting from revoking an old session through Telegram's session management, subject to Telegram's current restrictions. Do not automatically revoke unrelated devices or claim a failed/restricted revocation succeeded.

The supported recovery procedure excludes live authorization and browser grants. Restored `connected` flags, queued source jobs, callback references and pending revocation actions are historical data, not permission to resume source work. Keep recovered accounts/source work disabled until fresh Telegram identity is verified against the recorded account and a new authorization generation is established; quarantine old-generation control actions so they cannot revoke or reactivate the new session. Identity mismatch must preserve separate history and require explicit correction. Verify the recovered directory's ownership/permissions before opening it. This recovery reset is distinct from an ordinary restart in the same valid owner context.

No portable live Telegram session export, key escrow service or archive-encryption recovery password is introduced. The fuller export/backup/restore decision remains a later stage; the MVP still needs a documented consistent local recovery check for the archive it claims to retain.

Server/remote blob encryption, search/index exposure, provider-egress controls, key rotation/custody and cross-host recovery require a later-specific decision before those features ship. Multi-user/MCP grants retain their existing later ticket. None becomes a prerequisite to local archival functionality unless it changes a foundational contract.

## 7. Verification and review

The table records the state at the November 12 design review. For subsequent implementation evidence and the outstanding real-account gate, see the [Windows implementation status](baseline.md#windows-implementation-status).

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
