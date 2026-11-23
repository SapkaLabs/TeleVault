# Part 5 Windows performance and closing checks

The comparison uses the last pre-overhaul Windows .NET MVP at `4d52b754072e29ccdaa759b868950f50eee047cf` and the Part 4 integration at `825098e39ee65822896dc17008f9dc21645b6121`. The Windows desktop qualification target is Windows 11 x64. [ADR 0009](../../docs/adr/0009-windows-only-mvp-desktop-qualification.md) describes the post-MVP platform and diagnostics work.

Builds, tests and measurements in this record ran on OPERON-BENCH. Windows 11 Pro 25H2 build 26200.9974 exposed two Intel Core i9-14900K cores, four logical processors and 8,588,820,480 bytes of RAM. The filesystem is NTFS on a 128 GiB Microsoft virtual SAS disk. The browser is Microsoft Edge 158.0.4370.33. The SDK was 11.0.100, the shared frameworks 11.0.0, and the reader was built with Node 24.12.0 and npm 11.6.2. The [build and component results](bench-build-and-component-results.json) include the pinned archive transfers, exact build configuration, runtime and dependency inventories, notice digests, per-test outcomes and initial benchmark observations.

## Compared packages

Each package is Release win-x64 and framework-dependent. ZIP sizes use the same uncompressed packaging method.

| Package | ZIP bytes | SHA-256 |
| --- | ---: | --- |
| MVP | 85,603,567 | `81fdd972fe8d4ac37fb53262ea0baabecea81ca4ac7cdd76902fceae82df716c` |
| Overhaul | 225,078,394 | `353a5f8651ff6430b942b7323ebb67e6b268cbe537e0b7096a6cb9b590ffb770` |
| Overhaul ReadyToRun | 341,387,194 | `7037112896395f17540f9350c853f04f720f68444601bb854891dc0f015cf34c` |

The ReadyToRun build has a managed native header and adds 116,308,800 ZIP bytes (51.7%) over the default overhaul package. The default stays framework-dependent without ReadyToRun. Native AOT was not run. EF Core's current precompilation is experimental and excludes dynamic query composition used in the archive reader. WTelegramClient's project documentation gives no Native AOT compatibility guarantee. [Microsoft EF Core precompilation limitations](https://learn.microsoft.com/ef/core/performance/nativeaot-and-precompiled-queries#limitations) · [WTelegramClient](https://github.com/wiz0u/WTelegramClient)

## Workloads

The owner approved 1 workspace, 2 synthetic Telegram accounts, 40 chats and 100,000 messages for the desktop workload, and 5 workspaces, 10 Telegram accounts, 1,000 chats and 10,000,000 messages for the scale workload. The [fixture](../../dotnet/qualification/ReaderBrowserFixture/BenchmarkArchive.cs) stages each schema with the same chat names, message bodies, source timestamps and search term distribution. The ordinary worker initializes the archive and the fixture seeds its history offline. The seed verifies foreign keys and the number of observations and search rows. Read operations use workspace 1 in each build. Other workspaces supply data volume and competing FTS rows. The [synthetic Telegram source](../../dotnet/qualification/ReaderBrowserFixture/BenchmarkSource.cs) provides deterministic capture and a small PNG. No external Telegram account or existing archive is involved.

The desktop seeds took 11.3 and 31.7 seconds and occupied 32,903,168 and 50,679,808 bytes respectively. These are fixture preparation observations. The scale seed requires bench capacity for both native archive formats, WAL and profiling. The desktop row sizes project to roughly 8.4 GB across the two scale databases.

## Performance results

The initial fixture-ready observation measures process launch until the benchmark worker can mint a browser launch. It uses one process per build on the desktop archive, before opening Edge. The Windows control-window and usable archive-page measurements have separate endpoints.

| Metric | Desktop MVP | Desktop overhaul | Scale MVP | Scale overhaul |
| --- | ---: | ---: | ---: | ---: |
| Fixture worker ready | 260.7 ms | 1,178.5 ms | Not run | Not run |
| Fixture working set at ready | 48.82 MiB | 109.65 MiB | Not run | Not run |
| Fixture private bytes at ready | 13.37 MiB | 47.84 MiB | Not run | Not run |
| Launch to ready control window | Pending | Pending | Pending | Pending |
| Launch to usable archive page | Pending | Pending | Pending | Pending |
| Memory at idle and during backfill | Pending | Pending | Pending | Pending |
| Live commit to browser display | Pending | Pending | Pending | Pending |
| Backfill admissions/s during second-account live capture | Pending | Pending | Pending | Pending |
| Conversation page and FTS search | Pending | Pending | Pending | Pending |
| Forced stop to reader and work recovery | Pending | Pending | Pending | Pending |
| Slow-reader memory and notification queue | Pending | Pending | Pending | Pending |

The initial overhaul observation reaches worker readiness later and uses more private memory. The overhaul initializes EF Core on the first mount and loads the access foundation. The initial samples establish the observed differences. Attribution awaits application traces. [Part 3 database measurements](../../docs/implementation/part3-archive-performance.md)

## Windows walkthrough

The pinned 825098e build passed 82 worker tests, 35 Windows tests and one packaged .NET Edge test. The eight cases that still launch the retired Rust fixture failed at startup with `spawnSync cargo ENOENT`. The overhaul archive has no Cargo manifest. [Replacement coverage #105](https://github.com/SapkaLabs/TeleVault/issues/105)

The [closing gate report](closing/closing-gates.txt) records 23 passing tests against DLLs matched to the shipped package. The stock executable identified each missing shared framework and exited with `0x80008096` before creating the disposable profile. SQLite 3.53.4 passed WAL, synchronous FULL, foreign keys and FTS5 readback. The scoped tests covered rollback and retry of the initial migration, refusal of a future schema without mutation and preservation of the saved checkpoint.

| Walkthrough | Current evidence | Outstanding |
| --- | --- | --- |
| 1. Open and connect | Pass on synthetic .NET and Edge fixtures for supported challenges, retry, browser reopen and independent accounts. Account tests covered cancelled attempts, failed revocation and pause across verified restart. | Stock clean-profile launch and authorized Telegram checks are separate. |
| 2. Discover and select | Pass on Edge for named scoped discovery and applied revisions. Policy tests passed stale revisions, reselection and fencing of in-flight pages. | Native package walkthrough and two-tab stale-edit case. |
| 3. Capture and browse | Pass on fixtures for scoped timeline/search/history/originals, repeated edits, conflicting/deletion evidence and checkpoint independence. | Complete eight-scenario desktop Edge run and full media checks. |
| 4. Follow commits and restart | Pass on components for durable replay, prune floor, grant revocation, atomic rollback, stale generations and backfill recovery. | Measured forced process stop and the packaged transport/backoff cases. |
| 5. Interrupt storage | Pass on components for staged/published/unattached recovery, verified copy resume and interruption, pressure margin and fresh restore selection. | Physical volume pressure or detach, end-to-end owner recovery and package replacement. |
| 6. Apply access controls | Pass on application isolation and Windows DPAPI/loopback tests. See the individual protocol and threat-model results below. | Final browser protocol qualification remains open. |
| 7. Desktop lifecycle | Pass on lifecycle tests for drain, stop/start, move and end-session handoff. Part 4 carries stock and synthetic native evidence on the constituent source. | Final-package native walkthrough needs its own record. |
| 8. Diagnostics | Pass on the package-matched writer for all six thresholds, format and correlation, synthetic redaction, startup and idle expiry, queue and drain, write denial and recovery, one within-day rollover, and retention across restart. The threshold probe passed on retry after an initial observation timeout tracked in [#107](https://github.com/SapkaLabs/TeleVault/issues/107). | Native diagnostic controls and orderly OS end-session remain part of the native walkthrough. Sustained TRACE and real UTC rollover follow [#106](https://github.com/SapkaLabs/TeleVault/issues/106). |

The [owner runbook](../../docs/implementation/windows-owner-runbook.md) covers normal use, storage and recovery. A qualified package and live-account results are release prerequisites.

The diagnostic package routes typed events through NLog 6.2.2 and Log4j 2.26.0 on IKVM with `RollingFileAppender` and `JsonTemplateLayout`. Production uses a 1,024-record queue, 16 MiB segments, a minutely UTC trigger, seven-day expiry and a 2,000,000,000-byte aggregate budget. The bounded cases scale segments to 4,096 B and the archive budget to 32,768 B, with a two-second trigger except when a case uses the production minute schedule. The burst dropped 78,957 records and drained in 308 ms. Write denial produced three health signals and one dropped record and then recovered. The retry admitted all 21 expected threshold records, with zero reported drops and a 23 ms drain. [Writer policy](../../dotnet/TeleVault.Desktop/Diagnostics/LogFilePolicy.cs) · [Diagnostic results](closing/diagnostic-results.json) · [Binary pins](closing/build-identity.json)

## Browser protocol and threat model

The owner accepted the [Part 4 merge](https://github.com/SapkaLabs/TeleVault/pull/102) with qualification limits. The approved packaged Windows handoff DLL denied the authenticated remote SMB client with Win32 5. Its comparator had succeeded. Automated approval review rejected the separate live-executable SMB check for possible cybersecurity risk before it returned a verdict. The remote result for the running executable is inconclusive. Part 5 retains that disposition.

| [Browser gate](../../docs/specs/local-access.md#browser-protocol-release-gates) | Result on the Part 5 candidate |
| --- | --- |
| 1. Launch and network | Not run on the Part 5 package in full. Part 4 passed dual loopback, proxy behavior, occupied-port refusal and retry. The owner accepted paired-listener failure evidence for the IPv6-unavailable case for the release. |
| 2. History and one-use proof | Pass on component proof, cancel, replay and expiry tests. Part 5 stock session-restore and old-origin checks pending. |
| 3. IPC identity | Pass for same-owner first-instance recovery in the Windows tests. Prior approved Part 4 evidence covers DACL, second-user/elevation denial and packaged DLL remote denial. Live-executable SMB remains inconclusive due to the approval rejection. |
| 4. Transport and admission | Pass on tested .NET handler admission and live SSE cancellation. Full packaged transport/deadline cases from Part 4 are carried into Part 5. |
| 5. Durable replay | Pass on component readback, prune and epoch tests. Full packaged restart, browser retry and resnapshot walk pending. |
| 6. Media and input controls | Pass for verified PNG display and download in packaged Edge, scoped ranges in Windows tests and grant caps in worker tests. Full packaged media, large originals and input/transport boundaries outstanding. |

| [Threat-model check](../../docs/specs/windows-mvp-threat-model.md#7-verification-and-review) | Result |
| --- | --- |
| Bootstrap, session and IPC | See gates 1–6. The .NET suite passed phase, one-use, isolation and revocation controls. Full packaged transport and identity limits are recorded above. |
| DPAPI synthetic account authorization | Pass for protected byte round trips, scope/generation fencing, replacement failure and revoked-file removal in the Windows tests. Prior Part 4 verifies rejection across actual Windows users. |
| Private data, temporary files, paths, responses and diagnostics | Pass for private copy target rejection and scoped originals in components. The package-matched diagnostic writer excluded the synthetic TRACE canaries and recorded only allowed fields. Complete packaged path and response checks remain in the browser gates. |
| Active attachments and mislabeled media | Pending on the final package. Part 4 proved attachment-only disposition for HTML, SVG and other unsupported types. |
| Pause, disconnect, retry, crash and full disk | Pass on component account fencing, recovered progress and synthetic pressure reserve. Physical disk pressure and end-to-end interruption pending. |
| Restore under a fresh owner | Pass for verified archive selection under a fresh profile and interrupted restore refusal at the component level. Full fresh-owner authorization and packaged recovery pending. |
| Independent adversarial design pass | Pass as design evidence from the threat-model review. Runtime evidence is recorded per check. |
| Server, remote and processor custody | Not run. The Windows release scope leaves these features under [#21](https://github.com/SapkaLabs/TeleVault/issues/21). |
| F01, forged/expired grant and fresh membership | Pass for local proof, scope, expiry and membership tests. Remote sign-in and workspace switching remain outside the local browser path. |
| F02, workspace isolation and stale grants | Pass for overlapping identities, scoped admission and membership revision fences. Grant administration UI is not delivered. |
| F03, scoped audit | Authorization rollback passed. A protected audit-read operation and its end-to-end checks remain under [#19](https://github.com/SapkaLabs/TeleVault/issues/19). |
| F04, revocation during work, stream, search and range | Pass for per-operation denied admission and active SSE closure. Packaged in-flight range and queued command cases still need final qualification. |
| F05, session/registration custody and fresh profile | See DPAPI and restore rows. Part 4 foreign-user results are component evidence. |
| F06, protected Windows activation | See gate 3. |
| F07, browser launch, restore and invalidation | See gates 1 and 2. |
| F08, switch workspace and retire the old grant | Not run. The Windows desktop browser is bound to one local workspace. Tests exercised subordinate account switch, synthetic foreign-workspace denial and grant revocation. |
| F09 and F10, Linux custody and handoff | Not run for Windows MVP. [#104](https://github.com/SapkaLabs/TeleVault/issues/104) |
| F11 and F12, macOS custody and handoff | Not run for Windows MVP. [#103](https://github.com/SapkaLabs/TeleVault/issues/103) |
| F13, OpenID Connect | Not run. The provider and its acceptance are deferred under [#19](https://github.com/SapkaLabs/TeleVault/issues/19). |

## Tickets open at the start of Part 1

| Ticket | Part 5 disposition |
| --- | --- |
| [#1 Decision map](https://github.com/SapkaLabs/TeleVault/issues/1) | Reviewed the current [baseline](../../docs/specs/baseline.md), [architecture](../../docs/specs/architecture.md) and [staged delivery](../../docs/planning/staged-delivery.md#final-overhaul-qualification). The ADRs and existing tracker items own the remaining choices. |
| [#14 Profiles and processors](https://github.com/SapkaLabs/TeleVault/issues/14) | The Media module defines later derivative and processor boundaries. Local original preservation passed component checks. Processing profiles, cancellation and remote execution are deferred. |
| [#15 Portable ownership](https://github.com/SapkaLabs/TeleVault/issues/15) | Local verified copy, interrupted copy and fresh selection passed components. Portable export/import format and independent recovery remain open. |
| [#19 Access and MCP](https://github.com/SapkaLabs/TeleVault/issues/19) | Scope, account grants, roles and revocation passed component checks. External sign-in, membership administration, protected audit read and MCP follow the later gate. |
| [#21 Keys and egress](https://github.com/SapkaLabs/TeleVault/issues/21) | Windows DPAPI and private paths passed the tested synthetic cases. Server keys, recovery custody and provider egress remain deferred. |
| [#22 Provider conformance](https://github.com/SapkaLabs/TeleVault/issues/22) | Local SQLite conformance passed the component suite. Distributed storage and remote backend selection remain open. |
| [#23 Rules and retention](https://github.com/SapkaLabs/TeleVault/issues/23) | Selected-chat capture, stale policy fences and retained originals passed synthetic checks. Ordered rules, re-evaluation and retirement policy remain open. |
| [#27 Support envelope](https://github.com/SapkaLabs/TeleVault/issues/27) | Windows 11 x64 only for the desktop MVP. The two other desktop hosts and service targets remain post-MVP. |
| [#40 One-account live](https://github.com/SapkaLabs/TeleVault/issues/40) | Awaiting synthetic and diagnostics gates. The owner can enter sign-in details directly on the bench. |
| [#41 Release package](https://github.com/SapkaLabs/TeleVault/issues/41) | Candidate digest and prerequisites recorded. Publication awaits qualification under #86, #40 and #73. |
| [#73 Two-account live](https://github.com/SapkaLabs/TeleVault/issues/73) | Awaiting synthetic and diagnostics gates. Both accounts require the owner-operated bench run. |
| [#86 Windows qualification](https://github.com/SapkaLabs/TeleVault/issues/86) | Current synthetic evidence and remaining gates are above. The Part 4 integration approval does not extend the scope of a release claim. |
| [#87 Headless deployment](https://github.com/SapkaLabs/TeleVault/issues/87) | The synthetic browser host and worker lifecycle tests ran without a desktop or display. Service packaging, remote authentication and supervised recovery remain deferred. |
| [#88 PostgreSQL and remote media](https://github.com/SapkaLabs/TeleVault/issues/88) | The provider seam and local contract suite are present. PostgreSQL migrations, remote originals and conformance runs are deferred. |
