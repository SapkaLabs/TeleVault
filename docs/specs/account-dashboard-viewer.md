# Account dashboard and Viewer

The dashboard is TeleVault’s signed-in home. It shows capture activity across the Telegram accounts the current principal can access. The Viewer opens one account archive and provides familiar Telegram-style chat browsing, with search, media, and captured history. Telegram account management lives in Configuration.

- [Product baseline and requirement provenance](baseline.md)
- [GitHub implementation backlog](https://github.com/SapkaLabs/TeleVault/issues/113)
- [Feature-to-ticket index and upstream coverage](../planning/account-dashboard-viewer-tickets.md)
- [Editable Pencil design](../design/televault-design-system.pen)

The editable canvas includes seven 1920 × 1080 Afterhours screens covering the all-accounts dashboard, account activity, Telegram account settings, the Viewer landing state, chat and message details, edit history, and chat export.

## Explicit requirements

- Use the compact operational layout discussed in the UI reference thread. Show combined activity across accounts, permit account drill-down, and distinguish shared worker RAM and storage from individual capture progress.
- Open the dashboard at `/`. Open the chosen account Viewer at `/{accountId}` and a chat at `/{accountId}/{chatId}`. Use consistent destination URLs for the rest of the application. The Viewer has a visible Dashboard action. Browser Back and Forward work throughout.
- Open Telegram account management from the dashboard. Add accounts through Configuration. Manage connection, capture and removal from the account's settings.
- Cover the behavior documented in the public Telegram-Archive Viewer guide. Include browser export to JSON and offline HTML. Exclude Docker-specific export commands. Use original TeleVault UI and code under the [existing licensing decision](baseline.md#licensing-and-reuse-decision-2026-11-12).
- Use a single dark Afterhours theme across the web UI. Design at 1920 × 1080 and include the guide’s narrow-screen features in the implementation backlog.

The visual direction and Configuration placement come from [Explore Telegram-Inspired Web UI Styles](t3-thread://v2/70d033e9-41cc-4d4d-bdcf-1b21c3ac94c4/41779846-6f99-4cdb-bfc9-30a640a70204). Viewer feature evidence comes from [Using the viewer](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/), read on 2026-11-24. This public guide and the repository's [pinned code snapshot](../../third_party/telegram-archive/manifest.json) are distinct sources. The guide describes upstream behavior. The criteria below are proposed TeleVault behavior and the feature index links the corresponding work.

## Proposed browser contract

Paths below use opaque TeleVault handles scoped to an authorized workspace and account. The example account `print-studio` is fictional.

| Surface | Route or URL state | Entry point |
| --- | --- | --- |
| Dashboard | `/` | Default after normal sign-in. The Viewer and Configuration link here. |
| Dashboard account work | `/?account=print-studio` | Select an account from the all-accounts table. |
| Telegram account settings | `/configuration/telegram-accounts` | Open Manage accounts on the dashboard. |
| Account Viewer | `/{accountId}` | Open viewer on an account row. |
| Chat | `/{accountId}/{chatId}` | Select a chat, search hit, or chat link. |
| Forum topic | `/{accountId}/{chatId}/topics/{topicId}` | Select a topic within the forum. |
| Message | `/{accountId}/{chatId}/messages/{messageId}` | Follow a copied archive link, reply, forward, or search hit. |
| Contextual Viewer state | Parent route with stable state for search, gallery, statistics, or feed | Open the corresponding Viewer action. |

Reserve settings and application paths when issuing account handles. A valid direct URL initializes the intended surface. Reload and sign-in preserve that destination where the principal still has access. Keep the existing supported reader links working for older bookmarks. Browser Back and Forward traverse dashboard, account, chat, and selected addressable contexts in order. Restore useful scroll, selection and focus after returning. Use transient overlays for information that need not be bookmarked, with dismissal returning focus to the opener.

Access resolves the principal and checks scope at every direct URL, data request or event subscription. Handle inaccessible and guessed routes without disclosing hidden account or chat existence. An application URL grants no access by itself. Reading and searching the archive continue independently of Telegram account connectivity, subject to the normal browser-access and worker lifecycle contracts.

## Proposed dashboard and configuration behavior

Open the all-accounts view with authorized summaries, one row per Telegram account, current work, progress and last activity. All-accounts activity keeps the account label beside each event. An account drill-down shows its backfill, live sync, media and processor work, including retries and failures. A stale metric displays its observation time. Unknown totals or progress stay unknown. Show shared RAM and storage once under Archive worker. When a denominator is available, label it explicitly, for example process memory versus total host RAM, or archive bytes versus available volume capacity.

The dashboard links to **Configuration → Telegram accounts**. Reuse the existing registration and protected browser login flow, account-specific recovery, selected-chat controls and capture policy. **Pause capture** retains authorization and data. **Disconnect account** revokes TeleVault’s Telegram session while preserving the account archive. Track unconfirmed revocation visibly. **Delete archive** is a separate confirmed operation. A disconnected account archive remains available when the current principal can read it. [Access and lifecycle rules](local-access.md)

## Proposed Viewer behavior

At the account route, show the searchable chat list and a prompt to choose a chat. At a chat route, give the central pane to the read-only timeline. Open the right pane for contextual chat or message information, media, and edit history. On narrow screens, use the chat list and timeline as separate views, and use sheets or a full-screen view for contextual controls. Keep Dashboard available from the account Viewer and preserve the selected account throughout nested navigation.

The Viewer’s search, change feed, media, export, and deep links stay within the account’s archive. The dashboard may aggregate operational state across accounts. Keep observations from different accounts distinct even when two accounts can see the same source chat. Browse the current projection and its captured text, media, reaction and deletion observations with available provenance. Accurately distinguish source dates from observation dates, and show incomplete capture or unavailable data. [Archive identity](windows-mvp-archive.md)

Use TeleVault’s committed events to update account freshness, jobs and the Viewer. Preserve the message at the reading position while new content arrives. Resume from the retained browser event cursor when possible and rebuild the authorized view when it expires. The Viewer reads stored data; Telegram acquisition and bounded reconciliation run through the matching account’s worker. [Jobs and browser replay](windows-mvp-jobs-events.md)

Use the same dark palette across the dashboard, account settings and Viewer regardless of the operating system preference. Preserve keyboard access, readable focus states and reduced-motion behavior. The 1920 × 1080 Pencil screens use a synthetic local workspace, four accounts and a print-studio conversation. The sample storage and activity values establish UI hierarchy.

The browser export dialog generates JSON or a self-contained HTML ZIP. The requested guide also documents a native command-line alternative. The backlog includes a separate authorized maintenance entry point that uses the same export operation and keeps the desktop startup interface intact. [Native export reference](https://geiserx.github.io/Telegram-Archive/reference/cli/#export-chat)

## Verification and handoff

The November 24 TeleVault testing-flow review found that the ordinary suite was already fast and that repeated bench qualification delayed delivery. The Atomar review showed what happens when feature checks run through isolated test hosts or repeat the same verification on each review. For this backlog, implement each feature through its shipped entry point and use the lightest check that verifies its behavior.

| Tier | What to run | When |
| --- | --- | --- |
| 1 | Focused automated unit or integration tests in TeleVault's normal suite, with synthetic accounts, temporary SQLite/files and injected time. Reuse the maintained .NET fixtures, test runner and configuration. Use unit tests for administrator behavior. | Closes feature tickets with the applicable regular CI green on the same revision. Reuse passing results for that revision. |
| 2 | Automated scale, performance and long-running checks grouped by affected area. | Separate work in a rare pipeline, or an explicitly authorized local run. |
| 3 | Real Telegram, actual OS or interactive browser behavior, installed Viewer and supported-device checks. | Separate validation with explicit owner authorization. |

Use small Tier 1 cases for the acceptance paths below. Routine agent verification on the owner’s target machine is limited to unit tests. Run the other unattended checks on the development host or in CI. Keep the commands and outcome brief. Use the runner’s duration report when available.

1. Verify dashboard visibility, stale resource values and state transitions with synthetic accounts, jobs and worker samples.
2. Exercise administrator setup and sign-in with unit tests. Exercise Configuration account operations with a fake Telegram adapter. Verify that account B is unaffected by A's lifecycle and that disconnect retains the archive.
3. Verify direct routes, reload, copied links, sign-in return, Back and Forward at the route and web host boundaries. With two scopes and repeated message IDs, verify authorization for messages, media, search, events and exports.
4. Feed a short sequence of live commits, edits, skipped media and source deletions to the reader. Verify reading position, media availability and observation provenance. Verify that the dark palette applies when the browser prefers light appearance.
5. Verify keyboard and responsive state through automated interaction tests, and exercise JSON and offline HTML exports with small fixtures and configurable limits. Cloud or browser installability, real touch or assistive-technology use, and export scale can be validated separately at the applicable tier.

At the first usable Viewer increment, the owner can launch the normal Windows build, sign in, open the dashboard, select an account and read a captured chat. Supply the runnable build and short instructions that state the .NET 11 Desktop and ASP.NET Core runtime requirements up front. The [existing one-account walkthrough](https://github.com/SapkaLabs/TeleVault/issues/40) tracks the owner's private live Telegram sign-in, chat selection and archive read. The Viewer backlog can close tested slices while separate validation remains pending.

If an owner walkthrough finds a defect, file the specific bug and cover the fix in the Tier 1 suite. When review is requested, focus on the shipped path, authorization and retained data, and reuse the current revision's existing test results.

## Implementation skills

Each [implementation ticket](../planning/account-dashboard-viewer-tickets.md) names the relevant skills. Apply them at the changed boundary.

| Work | Skills |
| --- | --- |
| Viewer and dashboard UI | `frontend-design` for screens and `typescript-best-practices` for TypeScript. |
| API and data access | `dotnet-webapi` for new or changed endpoint contracts and `optimizing-ef-core-queries` for EF Core query behavior. |
| Types, state and inputs | `principle-type-system-discipline`, `principle-model-the-domain` and `principle-boundary-discipline` as applicable. |
| Testing and review | `tdd` for requested test-first work at agreed public seams, `code-review` for a requested diff review and `cross-platform-validation` for explicitly requested platform validation. |
| Development setup | `setup-local-sdk` when the .NET SDK needs isolation. |

## Decision frontier

- [Choose account Viewer sharing and download restrictions](https://github.com/SapkaLabs/TeleVault/issues/114) covers later remote/share-link rights and the precise no-download permission matrix. The local administrator flow uses the existing access model.
- [Choose Viewer export consistency and size limits](https://github.com/SapkaLabs/TeleVault/issues/115) covers the snapshot boundary, size limits, revocation and interrupted downloads. [Choose portable export, verification and restore guarantees](https://github.com/SapkaLabs/TeleVault/issues/15) covers archive ownership and restore separately.
- [Choose transcode profiles and external processor contracts](https://github.com/SapkaLabs/TeleVault/issues/14) retains provider selection and content-egress decisions. Viewer transcript features can use captured, authorized results with synthetic test data.
