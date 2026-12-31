# TeleVault OpenSpec

Use [current specifications](#current-specifications) for implemented contracts and [changes](#outstanding-work) for proposed behavior, decisions and evidence still needed. The Windows application is in development. Implementation and release qualification are tracked separately.

## Current specifications

- [Windows desktop and diagnostics](specs/desktop/spec.md)
- [Administrator and reader access](specs/access/spec.md)
- [Telegram accounts and capture](specs/telegram-capture/spec.md)
- [Archive history and retention](specs/archive/spec.md)
- [Original media and recovery](specs/media/spec.md)
- [Dashboard, Viewer and search](specs/viewer/spec.md)
- [Download reporting and archive queries](specs/archive-services/spec.md)
- [Own-message removal](specs/own-message-removal/spec.md)
- [Local archive MCP](specs/archive-mcp/spec.md)

## Outstanding work

Start with Windows qualification and archive upgrades. Keep the release candidate fixed across the Windows, one-account and two-account checks. The other proposals can be reviewed independently unless their tasks identify a prerequisite.

| Proposal | Checklist | Imported open records |
| --- | --- | --- |
| [Qualify the Windows release](changes/qualify-windows-release/proposal.md) | [Tasks](changes/qualify-windows-release/tasks.md) | [#1](history/issues/1.md), [#40](history/issues/40.md), [#41](history/issues/41.md), [#73](history/issues/73.md), [#86](history/issues/86.md), [#105](history/issues/105.md), [#107](history/issues/107.md), [#109](history/issues/109.md), [#110](history/issues/110.md) |
| [Verify archive upgrades and recovery](changes/verify-archive-upgrades/proposal.md) | [Tasks](changes/verify-archive-upgrades/tasks.md) | [#205](history/issues/205.md), [#210](history/issues/210.md), [#236](history/issues/236.md), [#239](history/issues/239.md), [#241](history/issues/241.md) |
| [Verify the archive before capture](changes/verify-database-startup/proposal.md) | [Tasks](changes/verify-database-startup/tasks.md) | [#217](history/issues/217.md), [#219](history/issues/219.md), [#220](history/issues/220.md) |
| [Measure verified media backfill](changes/benchmark-media-backfill/proposal.md) | [Tasks](changes/benchmark-media-backfill/tasks.md) | [#200](history/issues/200.md), [#201](history/issues/201.md), [#202](history/issues/202.md), [#203](history/issues/203.md) |
| [Review own-message removal safeguards](changes/review-removal-safeguards/proposal.md) | [Tasks](changes/review-removal-safeguards/tasks.md) | [#186](history/issues/186.md), [#190](history/issues/190.md), [#191](history/issues/191.md), [#192](history/issues/192.md) |
| [Verify administrator password saving](changes/support-admin-autofill/proposal.md) | [Tasks](changes/support-admin-autofill/tasks.md) | [#112](history/issues/112.md) |
| [Decide MCP token management](changes/review-mcp-tokens/proposal.md) | [Tasks](changes/review-mcp-tokens/tasks.md) | [#247](history/issues/247.md), [#266](history/issues/266.md) |
| [Deliver requested recurring archive briefs](changes/schedule-archive-briefs/proposal.md) | [Tasks](changes/schedule-archive-briefs/tasks.md) | [#256](history/issues/256.md), [#261](history/issues/261.md) |
| [Define remote access and key custody](changes/define-remote-access/proposal.md) | [Tasks](changes/define-remote-access/tasks.md) | [#19](history/issues/19.md), [#21](history/issues/21.md), [#114](history/issues/114.md) |
| [Host the worker as a service](changes/deploy-headless-worker/proposal.md) | [Tasks](changes/deploy-headless-worker/tasks.md) | [#27](history/issues/27.md), [#87](history/issues/87.md) |
| [Support independently deployed archive storage](changes/add-remote-storage/proposal.md) | [Tasks](changes/add-remote-storage/tasks.md) | [#22](history/issues/22.md), [#88](history/issues/88.md) |
| [Define capture rules and media processing](changes/extend-media-processing/proposal.md) | [Tasks](changes/extend-media-processing/tasks.md) | [#14](history/issues/14.md), [#23](history/issues/23.md) |
| [Define portable archive restoration](changes/define-portable-restore/proposal.md) | [Tasks](changes/define-portable-restore/tasks.md) | [#15](history/issues/15.md) |
| [Qualify additional desktops and long-running diagnostics](changes/qualify-additional-platforms/proposal.md) | [Tasks](changes/qualify-additional-platforms/tasks.md) | [#103](history/issues/103.md), [#104](history/issues/104.md), [#106](history/issues/106.md) |

## Working agreement

1. Read the relevant contract, its supporting detail and the [glossary](../GLOSSARY.md). The [baseline](../docs/specs/baseline.md) records original scope and amendments. [Acceptance scenarios A01–A15](../docs/specs/baseline.md#acceptance-scenarios-for-the-first-complete-vertical-slice) describe proposed checks.
2. Update an existing change or run `npx --yes @fission-ai/openspec@2.5.0 new change <name>`. Write a proposal, tasks, a design when needed and requirement deltas for behavior changes. For evidence or decision work with no contract delta, set `skip_specs: true` in `.openspec.yaml`.
3. Keep unapproved choices in proposals. Record decisions and evidence alongside the change. Complete tasks only with evidence. Update the relevant supporting detail when a decision supersedes it.
4. Run `npx --yes @fission-ai/openspec@2.5.0 validate --all --strict`. Review and archive completed changes with the same CLI. Check the resulting current specs and links before committing. Use the [history](history/README.md) for provenance.

## Requirement traceability

The [baseline provenance](../docs/specs/baseline.md#requirement-provenance) distinguishes user direction (U), derived requirements (D) and evidence-informed additions (E). A row can span both current and deferred work.

| ID | Origin | Scope | Contract or proposal |
| --- | --- | --- | --- |
| R01 | U, amended | Implement the worker and desktop host in C# on .NET 11. Keep the current web reader/admin interface. Development uses installed .NET 11. | [Windows desktop and diagnostics](specs/desktop/spec.md) |
| R02 | U, amended 2026-11-20 and sequenced 2026-11-22 | Run locally with a browser reader and one native desktop control window for service, browser and tray actions. | [Windows desktop and diagnostics](specs/desktop/spec.md) |
| R03 | U | Support a headless archive worker as an OS service, controlled through the same web admin interface. Allow Docker deployment with independent database and media services. | [Host the worker as a service](changes/deploy-headless-worker/proposal.md) |
| R04 | U | Support independently configured metadata and binary storage. Use SQLite plus managed files locally and PostgreSQL plus durable remote media storage for larger installations. | [Archive history and retention](specs/archive/spec.md) · [Support independently deployed archive storage](changes/add-remote-storage/proposal.md) |
| R05 | U | Multi-tenant operation. | [Administrator and reader access](specs/access/spec.md) · [Define remote access and key custody](changes/define-remote-access/proposal.md) |
| R06 | U | Connect more than one Telegram account. | [Telegram accounts and capture](specs/telegram-capture/spec.md) |
| R07 | U | Configure accounts and perform Telegram login server-side through the browser. | [Telegram accounts and capture](specs/telegram-capture/spec.md) |
| R08 | U | Select channels, users, and chats with flexible rules. | [Telegram accounts and capture](specs/telegram-capture/spec.md) · [Define capture rules and media processing](changes/extend-media-processing/proposal.md) |
| R09 | U | Support media rules, including later reduced-quality transcoding and post-capture compression of selected stored media under an explicit policy. | [Original media and recovery](specs/media/spec.md) · [Define capture rules and media processing](changes/extend-media-processing/proposal.md) |
| R10 | U | Browser receives fresh updates immediately. | [Dashboard, Viewer and search](specs/viewer/spec.md) |
| R11 | U | Provide an MCP server. | [Local archive MCP](specs/archive-mcp/spec.md) |
| R12 | U | Integrate third-party media-to-text processing. | [Define capture rules and media processing](changes/extend-media-processing/proposal.md) |
| R13 | U | Built-in media transcoder. | [Define capture rules and media processing](changes/extend-media-processing/proposal.md) |
| R14 | U | Use a familiar Telegram Web-like main interface, informed by Telegram-Archive and adapted for archive browsing, account controls and application settings; pixel-perfect reproduction is not required. | [Dashboard, Viewer and search](specs/viewer/spec.md) |
| R15 | U, amended 2026-11-24 | Preserve all-media capture in chosen chats and configure the data directory at startup. | [Windows desktop and diagnostics](specs/desktop/spec.md) · [Original media and recovery](specs/media/spec.md) |
| R16 | D | Apply normal configuration changes live, retaining Telegram authorization and archive content. | [Telegram accounts and capture](specs/telegram-capture/spec.md) · [Define capture rules and media processing](changes/extend-media-processing/proposal.md) |
| R17 | D | Durable synchronization and processing recover after interruption. | [Archive history and retention](specs/archive/spec.md) · [Original media and recovery](specs/media/spec.md) |
| R18 | D | Share authorization and application behavior across UI, HTTP, MCP, and callbacks. | [Administrator and reader access](specs/access/spec.md) · [Local archive MCP](specs/archive-mcp/spec.md) |
| R19 | D | Protect credentials and sessions; provide auditability and recoverable key management. | [Administrator and reader access](specs/access/spec.md) · [Define remote access and key custody](changes/define-remote-access/proposal.md) |
| R20 | E; U history clarification (2026-11-12) | Preserve full captured text/media change history, including deletion observations, as explicitly clarified above. Meaningful metadata and processing provenance remain evidence-informed additions. | [Archive history and retention](specs/archive/spec.md) |
| R21 | E | Provide export/import and archive verification appropriate to long-term ownership. | [Define portable archive restoration](changes/define-portable-restore/proposal.md) |
| R22 | U | Provide detailed diagnostics before the first live collection, with selectable severity, launch/version correlation, and library-managed rotation and expiry. | [Windows desktop and diagnostics](specs/desktop/spec.md) · [Qualify additional desktops and long-running diagnostics](changes/qualify-additional-platforms/proposal.md) |

## Acceptance scenarios

These checks retain the [original proposed scenarios](../docs/specs/baseline.md#acceptance-scenarios-for-the-first-complete-vertical-slice). Their inclusion here records scope, without claiming that a test ran or passed.

| Check | Expected observation | Where to verify |
| --- | --- | --- |
| A01 | A fresh archive allows login and named chat discovery. | [Provisioning](specs/telegram-capture/spec.md#requirement-provisioning) |
| A02 | Restart retains both sessions. Revoking one leaves the other operational. | [Live account checks](changes/qualify-windows-release/tasks.md) |
| A03 | Foreign workspace IDs and revoked subscriptions cannot return protected data. | [Access](specs/access/spec.md) and [MCP](specs/archive-mcp/spec.md) |
| A04 | Concurrent edits conflict visibly. Advanced rules explain inherited selections. | [Live changes](specs/telegram-capture/spec.md#requirement-live-policy-changes) and [rules proposal](changes/extend-media-processing/tasks.md) |
| A05 | A disconnected browser catches up or receives a resync instruction. | [Browser recovery](specs/viewer/spec.md#requirement-browser-recovery) |
| A06 | Interrupted publication never presents partial bytes as complete. | [Media](specs/media/spec.md) and [provider proposal](changes/add-remote-storage/tasks.md) |
| A07 | A playable derivative reports actual size and failed conversion preserves the original. | [Processing proposal](changes/extend-media-processing/tasks.md) |
| A08 | Duplicate or forged callbacks cannot replace newer results or cross workspace boundaries. | [Processing proposal](changes/extend-media-processing/tasks.md) |
| A09 | Insufficient storage pauses applicable work with a visible reason. | [Verified publication](specs/media/spec.md#requirement-verified-publication) |
| A10 | An interrupted copy resumes and verifies bytes before cutover. | [Storage proposal](changes/add-remote-storage/tasks.md) |
| A11 | Account, peer and migration boundaries prevent unrelated histories from merging. | [Archive identity](specs/archive/spec.md#requirement-observation-identity) and [selection](specs/telegram-capture/spec.md#requirement-selection-and-backfill) |
| A12 | Excluded media retain an explanation when policy permits and can be reconsidered after a rule change. | [Rules proposal](changes/extend-media-processing/tasks.md) |
| A13 | A retired server worker cannot commit after a new owner takes over. | [Headless proposal](changes/deploy-headless-worker/tasks.md) |
| A14 | Restore verifies a disposable archive, its blobs and separately protected keys. | [Restore proposal](changes/define-portable-restore/tasks.md) |
| A15 | The packaged desktop handles relocation and an actual Windows end-session event during active work. | [Windows qualification](changes/qualify-windows-release/tasks.md) |
