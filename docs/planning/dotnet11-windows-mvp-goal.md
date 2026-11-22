# T3 Code goal for the TeleVault Windows 11 MVP

Historical Windows MVP implementation brief. Its former reference compatibility and release sequence are superseded by the [overhaul clarification](../specs/baseline.md#overhaul-clarification-2026-11-21) and [final qualification](staged-delivery.md#final-overhaul-qualification).

Create and pursue one persistent goal in `SapkaLabs/TeleVault`: **deliver the framework-dependent C#/.NET 11 Windows desktop MVP, qualify it for one-account Telegram collection, and publish the tested artifact and owner runbook.** Carry implementation through the 12 tickets below. Use their acceptance criteria, native GitHub blockers and merged work to track progress across sessions.

## Start from the right revision

Read the repository’s `AGENTS.md`. The .NET requirements are in the [specification PR](https://github.com/SapkaLabs/TeleVault/pull/77). If those documents are absent from the implementation checkout, read the [pinned delivery spec](https://github.com/SapkaLabs/TeleVault/blob/394cc569fc470957c4e6d47528d241a537329984/docs/planning/staged-delivery.md) and its linked contracts directly. Use the [Rust Windows build](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b) as the behavioral reference. Check current ticket status, existing branches and PRs before starting or resuming work. Continue from accepted changes and preserve unrelated work in the checkout.

## Use the installed .NET and C# skills

For each implementation ticket, use the narrowest installed skill that owns the work. Use `csharp-expert` to select the specialist when the choice is unclear and for C# language work without a narrower owner. Apply `dotnet-webapi` to ASP.NET Core endpoints and their existing browser contracts, `setup-local-sdk` when .NET 11 SDK isolation is needed, `msbuild` for project imports, targets or build diagnostics, and `csharp-refactoring` for behavior-preserving changes to existing C#. Use `codebase-design` at the worker/host and metadata/media boundaries. Resolve skills in the environment performing the work and read their instructions before applying them.

## Qualify interactive behavior on OPERON-BENCH

Delegate interactive Windows app tests, browser tests, applicable extension tests, screen capture and visual inspection to **OPERON-BENCH** through T3 Linked Environments. Resolve the named environment and confirm the Windows host and usable interactive session there. Give the bench the ticket, scenario, expected behavior, candidate commit and artifact SHA-256. Verify the artifact digest on the bench before launching it.

Use disposable synthetic fixtures for captures. Inspect the resulting images on OPERON-BENCH and return the requested image files or accessible attachments with the observed result, host, revision and digest. Exercise existing extension behavior when a ticket calls for it. If the bench, its interactive session or the matching build is unavailable, report the specific blocker and affected checks, keep those gates pending and continue independent work. Keep the one-account live authorization separate from bench delegation.

## Work in dependency order

| Ticket | Deliverable | Open prerequisites when this goal was written |
| --- | --- | --- |
| [76](https://github.com/SapkaLabs/TeleVault/issues/76) | Qualify a maintained .NET logging provider and file target on Windows | Can start immediately |
| [78](https://github.com/SapkaLabs/TeleVault/issues/78) | Qualify protected Telegram sessions, media renewal and recovery at the archive commit boundary | Can start immediately |
| [79](https://github.com/SapkaLabs/TeleVault/issues/79) | Build the desktop host and platform-neutral archive worker using installed .NET 11 | Can start immediately |
| [80](https://github.com/SapkaLabs/TeleVault/issues/80) | Port the SQLite/FTS5 writer and managed local media store, including recoverable cutover | 79 |
| [81](https://github.com/SapkaLabs/TeleVault/issues/81) | Port account login, selection, live capture and backfill | 78, 80 |
| [82](https://github.com/SapkaLabs/TeleVault/issues/82) | Port durable jobs, original media downloads and committed browser replay | 80, 81 |
| [83](https://github.com/SapkaLabs/TeleVault/issues/83) | Serve the existing browser reader and administration through ASP.NET Core | 81, 82 |
| [84](https://github.com/SapkaLabs/TeleVault/issues/84) | Restore the singleton desktop window, tray, browser reopen, archive moves and OS shutdown | 79, 80 |
| [85](https://github.com/SapkaLabs/TeleVault/issues/85) | Integrate correlated diagnostics and native GUI/CLI level controls | 76, 79, 84 |
| [86](https://github.com/SapkaLabs/TeleVault/issues/86) | Qualify the integrated Windows 11 candidate using synthetic archives | 82, 83, 84, 85 |
| [40](https://github.com/SapkaLabs/TeleVault/issues/40) | Qualify live Telegram interoperability with one separately authorized owner account | 76, 86 |
| [41](https://github.com/SapkaLabs/TeleVault/issues/41) | Publish the qualified artifact, digest, runbook and release record | 40, 86 |

For each ticket, read the current issue and its linked spec. Attach the implementation revision, tests and sanitized evidence to the ticket or its linked PR. For the two Wayfinder qualifications, record the tested version, configuration, verdict and limitations before dependent code adopts a library. If a candidate fails, exercise a viable alternative and carry on with independent tickets. Escalate any change to the owner’s durability, privacy or retention requirements.

## Preserve these acceptance boundaries

- **Build and hosting.** Use the installed .NET 11 SDK and Windows Desktop/ASP.NET Core shared runtimes. Check actual versions and use the setup-local-sdk guidance if SDK isolation is needed. Produce framework-dependent Windows x64 output. Keep Windows-specific UI and lifetime handling outside the worker. Give metadata and binary storage independent interfaces. Headless service delivery, PostgreSQL, remote object storage, media compression and a second live account belong to later work.
- **Desktop and reader.** Start one window and one worker by default. Preserve the existing browser reader/admin. Close and Minimize hide to tray, Maximize is disabled, and Open browser restores authorized access. Confirmed Stop drains the whole service, including the reader. Start uses the same archive. Native Settings remains accessible while stopped. A folder move blocks desktop actions, stops the service through copy/verification/cutover, and preserves a recovery path after interruption. Exercise actual Windows end-session handling.
- **Archive and account continuity.** On a disposable copy of a Rust-created archive, compare retained revisions, original-byte hashes, selections, pause states and committed checkpoints before and after cutover. A fresh Telegram sign-in is allowed when necessary. Verify the account identity before resuming. Exercise restart on both sides of a commit and a media publication, plus two synthetic accounts with overlapping identifiers.
- **Diagnostics before live use.** Apply the [full logging contract](https://github.com/SapkaLabs/TeleVault/blob/394cc569fc470957c4e6d47528d241a537329984/docs/specs/windows-diagnostic-logging.md). Exercise all six thresholds from TRACE through FATAL, development TRACE, persistent GUI/CLI changes, and correlation by UTC day, launch, service run, operation and build. Demonstrate library-managed seven-day expiry and oldest-first eviction under the shared roughly 2 GB budget across all launches, including active files. Verify idle expiry, startup cleanup, peak footprint, bounded shutdown and TRACE redaction. A file-count estimate or application-written cleanup loop fails this gate.

## Live handoff and completion

Drive the synthetic walkthrough through ticket 86 and identify the exact Windows 11 artifact by commit and digest. Before ticket 40 uses an account, obtain the owner’s explicit authorization for the live exercise and arrange private sign-in through the application. Keep credentials, account identifiers and captured content out of chat, tickets, fixtures and diagnostic evidence. Preserve the external Telegram-Archive installation. If the owner is needed, give them the tested artifact, the precise interaction needed and the checks already passed. Keep the live and release tickets pending until their evidence exists.

Complete the goal when the tested implementation is integrated, the same release candidate has passed synthetic parity, diagnostics and the authorized one-account run, and the artifact, checksum, runtime prerequisites, operating/recovery instructions and sanitized release record are published. If the binary changes after qualification, identify and rerun affected checks on the replacement candidate. Return the download link, digest, runbook and ticket-by-ticket evidence.
