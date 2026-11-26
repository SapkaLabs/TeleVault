# Windows MVP reader and configuration flows

Status: design selected by the agent on 2026-11-17 under the user's explicit delegation to settle routine specification choices and ask only at serious trade-offs or blockers. Authority: [Choose Telegram-style reader navigation and configuration flows](https://github.com/SapkaLabs/TeleVault/issues/25). The Windows implementation has a [packaged synthetic reader walkthrough](https://github.com/SapkaLabs/TeleVault/pull/54). The [desktop control window](desktop-lifecycle.md) is specified separately and remains to be implemented.

The Telegram Web-like main interface is an explicit U requirement in [R14](baseline.md#main-interface-clarification-2026-11-17). Exact navigation, layouts, defaults and presentation rules below are D decisions made under delegation, not invented user answers. They use the [pinned UI research](https://github.com/SapkaLabs/TeleVault/blob/19b3c716ca596e1f7e88d2ece11257bfb565fb49/docs/research/telegram-style-ui.md) and preserve the accepted [archive](windows-mvp-archive.md), [policy](windows-mvp-policy.md), [access](local-access.md), [Telegram](windows-mvp-telegram.md), [jobs](windows-mvp-jobs-events.md) and [storage](windows-mvp-storage.md) contracts.

## Selected reader structure

The application opens into its reader after setup. A separate dashboard is not the landing page. The primary screen has an account-scoped chat list and a conversation; chat information, captured history and shared media open in a contextual panel. This follows the user's familiar navigation preference without adopting Telegram messaging actions or upstream source/assets.

| Surface | Chosen behavior |
| --- | --- |
| Account selector | At the top of the left pane: current account name/avatar, connection/capture summary, other connected or retained disconnected accounts, and Add account. Switching changes the reading scope only; other accounts keep capturing. No merged All accounts conversation/search view in MVP. |
| Chat list | Search at the top; selected/captured chats below with avatar, observed name, current captured preview and source-message time when known. Keep known source time distinct from last capture time. Archived chats remain listed after deselection/disconnect. Use selection/paused/attention indicators, not invented Telegram unread/read-receipt state. Newly fetched old history must not reorder the list as if it were a new source message. |
| Primary navigation | Discover chats, Capture status and Settings are explicit labeled entries in the left pane's menu/footer. Compact attention counts are links to scoped status, not another dashboard. A visible Discover chats action also appears in the empty list. |
| Conversation | Header identifies account and chat, offers in-chat search, Capture and Details. A chronological conversation shows the current confirmed projection, dates, sender attribution, replies and media groups. The selected account's own outgoing messages may align right; other messages align left. Unknown sender/time stays explicit. No compose/send/source-delete controls. |
| Context panel | One panel at a time: Details, Media or Captured history. Opening a message's history preserves the chat and reading position. Closing returns focus to its trigger. Media returns to the owning message/revision. |
| Settings/status/discovery | Open as full content views within the same application shell, with an explicit Back to chat action. Account context stays visible. Prefer a full view to nested modal dialogs; use a dialog only for a brief confirmation such as disconnect. |

Use stable workspace/account/chat/message references for navigation. Names and numeric Telegram message IDs are not unique keys. Backend authorization validates every scope, including history, search, media and events. Account switching clears old account data/loading requests from the visible view; late results cannot populate the new scope. Do not use another account's copy of a group to fill missing content.

On a wide window, show the left list, conversation and optional panel. Collapse the panel into the content area when three panes cannot remain readable; on a narrow window show list, conversation or detail as successive views with Back. The account/chat title remains visible at each step. This is responsive Windows-browser behavior, not a promise of mobile-platform support. Do not require precise desktop dimensions for the workflow.

## First launch, discovery and selection

1. The executable opens the authorized browser. If first setup is incomplete, show its next incomplete step: suitable local archive folder, Telegram application registration, then connect an account. A configured registration is reused when adding another account.
2. Explain `api_id`/`api_hash` as Telegram application registration, separate from account phone/code/2FA. Link to Telegram's registration instructions. Codes, passwords and authentication grants are not generic settings values.
3. Account login exposes the actual supported challenge, resend eligibility, retry, cancel and unsupported/error outcomes. Do not promise SMS or offer account creation/recovery as an automatic fallback. On browser reopen, retrieve the existing attempt's status instead of starting another login.
4. Once connected, Discover chats searches/paginates accessible names independently of archived messages. Show chat name, type and selected state, with available disambiguating context for duplicate names; no requirement to enter IDs. Connection alone selects no chats.
5. Selection edits form a draft with a visible count. Save selection submits one desired policy revision. Show Saved / Applying / Applied or the explicit failure/conflict. Do not silently save each checkbox or report applied before the backend acknowledges it.
6. Applied selection starts live capture and accessible historical backfill with live work prioritized. The reader becomes usable immediately as data becomes available; never force completion of backfill before entry. Deselection stops new capture and pauses unfinished downloads, retaining content/progress. Reselect resumes eligible work and reconciliation.

Selecting all currently discovered chats is an explicit bulk action over the known result set, not a subscription to future chats. Label the scope and number clearly; do not hide an automatic-all-future rule behind Select all. Verified migration continuity remains the separately accepted exception. If discovery is incomplete, do not describe the selected list as every accessible chat.

## Reading, captured history and media

- Render ordinary source content as data, with text escaping and the existing safe-preview/attachment policy. No automatic execution or external resource fetch just because archived text/HTML points to it. External links require a user action and do not receive an owner credential.
- New messages follow the conversation only while the user is at the newest position. If reading older content, preserve the stable message/offset anchor and show New messages / Jump to newest. Backfill insertion, media sizing, list reorder and event resync must not pull the reader away or lose keyboard focus.
- Show an Edited/history affordance when retained observations establish it. Captured history presents chronological observation order with separately labeled source timestamps and provenance; observation order is not represented as proven source order. Full captured transitions such as `abc → abc123 → abc` remain inspectable. Ambiguous observations get an explicit unconfirmed/ordering-uncertain label and cannot silently replace confirmed current content.
- A source deletion uses a compact, initially collapsed **Deleted in Telegram** row, retaining sender/date context where known plus View captured history. Expansion reveals the latest retained content with the deletion marker still visible. This is reversible display state, not erasure. Search navigation may expand a matching deleted row while retaining the label. Do not show a guessed source deletion timestamp; say Observed deleted at when that is the available evidence.
- Each media revision shows its own availability: downloading, waiting, paused, failed/Needs attention, available, or source-unavailable/not captured. A newer original never substitutes for unavailable older bytes. A missing/full archive root is a storage condition, not proof the individual media was deleted.
- Inline preview covers only supported safe media. Other retained formats remain downloadable through the same authorization seam when available. The UI must not promise playback of every captured format or silently transcode during MVP. A lightbox/gallery preserves message/revision provenance and has Back to message.
- Chat details show capture selection, account control state, known coverage, last successful activity and relevant uncertainty. Do not label incomplete/backfilled history Complete without the precise coverage evidence the backend supplies. Verified migration presents a linked transition retaining original chat identities, not an invisible merge.

## Search and reading preferences

Default search covers the current confirmed projection of the selected account, with This chat as an explicit narrower scope. Chat-name matches and retained-message matches are separate groups. Search results include account/chat, relevant time, a safe excerpt and source-deleted/history indicators, and navigate to the exact context. Use paginated bounded results and preserve the query/result position on Back. Search text is not stored in diagnostics or URLs.

For a source-deleted message, the searchable retained text is its latest confirmed pre-deletion content, visibly tagged Deleted in Telegram; the result references that retained observation. Unresolved candidates do not silently replace the searchable confirmed version. Earlier superseded versions remain available through full captured history, but a dedicated all-revisions full-text index/filter is deferred. This limits the initial search surface without discarding or restricting access to historical observations.

Keep exact reading anchors, open history, search drafts and unsaved nonsecret configuration drafts in tab memory. Authenticated owner-scoped preferences may retain the last selected account and chat in the application's local metadata so a legitimate reopen returns to familiar context. Persist only the account and chat references. These preferences do not grant access and are revalidated against the current workspace. A missing remembered target falls back to the account list with an explanation. No cross-restart exact pixel-position guarantee is required. Independent tabs do not force one another to navigate. A last-active preference is only a default for a future launch.

Browser closure/refresh or absolute grant expiry follows the [administrator sign-in policy](local-access.md#launch-and-browser-session-lifecycle). Show the administrator sign-in form and reject subsequent protected requests. A browser connection failure shows capture status as unknown until reconnected; it must not imply that the backend is either healthy or stopped. Reauthentication resumes the current server-side account/login/work state. Already delivered content cannot be cryptographically recalled.

## Capture status and account controls

Separate live capture, backfill, media work, storage and browser connectivity. Offer account filtering and links to the affected chat/item. Use the job contract's meaningful states: running, retry scheduled, waiting on a known condition, intentionally paused, Needs attention, source unavailable and completed. A single green Connected badge must not hide failed downloads or unknown coverage.

Display durable counts/bytes/progress only when supplied. Show a count of completed work without a fake total-history percentage or invented ETA. Needs attention provides reason and Retry; retry cannot override an account pause, policy deselection, missing storage or Telegram wait. Show safe user-facing reasons and redacted diagnostics, never raw exception bodies or credentials.

Pause capture and Resume capture are immediate explicit account commands, separate from selection edits. Disconnect account requires a concise confirmation explaining that capture stops, only TeleVault's Telegram authorization is revoked and retained archive content remains. Pending/failed remote revocation remains visible and blocks capture; do not report Disconnected prematurely. Reauthorization verifies identity before attaching to the retained archive. The MVP exposes neither source-message deletion nor an archive-purge tool; a future purge requires its own settled lifecycle.

## Settings and configuration behavior

| Section | MVP behavior |
| --- | --- |
| Telegram application | Configured/not configured state and a non-secret registration reference. Write-only `api_hash` updates; never read it back. Blank replacement means unchanged. Existing dependent sessions block in-place replacement and explain deliberate disconnect/reconnect. |
| Telegram accounts | Add, inspect connection/capture state, continue/cancel an existing login, reauthorize, pause/resume and disconnect per account. Use masked identity in summaries and keep credentials out of navigation/history. Retained disconnected archives remain readable. |
| Capture and storage | Show account-scoped chat selection, saved/applied policy state, active archive folder, free space and storage pressure. Show how to exit, move the data directory and restart with its new path. All-media capture remains supported. [Folder change workflow](windows-mvp-storage.md#relocate-the-data-directory) |
| Local access/about | Reopen instructions, safe instance/version information and the separation between browser access and ongoing capture. No raw browser-token field or session-export command. |

Later provider credentials, MCP grants, advanced policies, transcoding and multi-user administration have planned extension points, not disabled placeholder forms or setup prerequisites in the MVP. Telegram app registration, Telegram account sessions, provider API keys and application/MCP access remain separate responsibilities. Do not invent a generic Tokens page.

Forms validate before submitting and display committed versus applied state. Concurrent edits use configuration revision checks. On conflict, keep the nonsecret draft in memory, fetch current values and let the owner review/reapply deliberately; do not silently overwrite or blind-retry. Secret inputs clear after completion/cancellation or conflict and must be re-entered when needed. Errors do not echo secrets. UI masking is not storage protection; retain the accepted backend DPAPI/transient-input contracts and verify actual browser input/restore behavior at release.

## Visual rules and accessibility

Use an original, restrained Telegram-like conversation layout: aligned chat rows, clear selected state, readable grouped bubbles, consistent avatars and quieter metadata. The conversation is the main surface, not a hero banner or a grid of metric cards. No Telegram logos, copied wallpaper, upstream icon/CSS assets or product-imitation branding. Original/separately licensed assets follow the existing MIT/notice decision.

Use a single dark theme across the browser UI, including first launch and sign-in. The [TeleVault design system](../design/televault-design-system.pen) defines the Afterhours design reference. Use Segoe UI Variable or Segoe UI with a system sans fallback for the Windows reader. Start near 15 px message text, 20 px view title and 12–13 px metadata. Support browser zoom and reflow. Convey status with text or icon shape as well as color. Verify contrast and focus in actual rendering.

Keyboard users must reach account selection, chat list/search, conversation actions, history, settings and Back/close. Use native controls/appropriate list semantics, visible focus, useful accessible names and restored focus after overlays. Preserve focus through live updates; announce status summaries without reading every arriving message aloud. Respect reduced motion; prefer user-triggered transitions only. Long names, long messages, unavailable avatars, empty/loading/error states and a narrow or zoomed Windows browser must remain usable.

The design was checked against the brief: a messaging-style reader makes browsing primary; archive revision/coverage controls add necessary meaning; settings remain sectioned; server internals are not product navigation. Density alternatives and ornamental polish do not delay the first usable Windows reader. No visual prototype is required to decide these reversible layout defaults; actual rendering validation remains part of implementation.


## Interface obligations and acceptance

The UI consumes the account-management, policy, archive, blob and delivery modules through their application interfaces, not direct database or Telegram library access. Those interfaces must supply scoped account/chat discovery, revision-checked policy commands, paginated current/context/history/search/media reads, distinct availability/coverage states, authorized range/download delivery and snapshot/high-water resync. Represent hidden/unknown/unsupported states explicitly rather than making the frontend infer them. Credentials and raw library exceptions never become general view models. The [module contract](module-interfaces.md) selects React/TypeScript and describes the versioned HTTP exchanges. Concrete packages and schemas are verified during implementation.

These eight synthetic scenarios refine R02/R06/R07/R08/R10/R14/R15/R16/R17/R19/R20 and applicable A01/A02/A03/A05/A06/A09/A11–A13. The Windows qualification records the exercised scenarios and tested configuration. [Packaged reader walkthrough](https://github.com/SapkaLabs/TeleVault/pull/54)

1. Empty workspace → configured registration → Account A login → named discovery before capture → save one chat selection → applied/live/backfill states → readable text/media. No other chat auto-enrolls.
2. Account A and B both observe Demo Group differently. Switching, search, history and media never merge them; pausing/reauthorizing A leaves B capturing. Late A responses cannot populate B's screen. Disconnected A remains readable.
3. Inspect `abc → abc123 → abc`, a media A/B replacement and a source deletion. Retain distinct captured observations and old bytes, collapse/expand deletion presentation, label unknown times and unavailable older bytes, and keep ambiguous evidence separate from confirmed current results.
4. Receive live messages/backfill while reading an old message with history open. Preserve focus/anchor, show a newest-message affordance and return from search/media to exact context. A deleted-content search hit stays labeled; superseded versions remain accessible through history.
5. Two tabs edit selection. Reject the stale revision, retain the nonsecret draft and require deliberate reapply. Deselect during a download, retain progress, reselect and resume eligible work without another Telegram login.
6. Exercise known wait, low/missing storage, persistent unexpected failure and manual Retry. No fake completeness/ETA, no bypass of pauses/conditions and no automatic original deletion. Keep backend and browser connectivity states distinct.
7. Expire browser access or refresh/reopen during login and capture. Resume the existing backend attempt/state, reject old grants and re-establish authorized snapshot/replay. Preserve all remaining [browser release gates](local-access.md#browser-protocol-release-gates).
8. Keyboard/zoom/narrow-window walkthrough of account switch, discovery, search, conversation, history, media, settings and disconnect confirmation; inspect empty/loading/conflict/error/unsupported-login views. Record actual Windows/browser evidence during implementation.

## Alternatives and escalation boundary

A dashboard-first product obscures the requested reader; a merged multi-account feed conflicts with accepted independent account archives. Always-visible three panes fail narrow windows. Native messaging controls suggest unsupported actions. Immediate checkbox writes hide policy batching/conflicts. Full all-revisions search and a settings page for every future integration enlarge the MVP without being necessary to preserve data. These alternatives are not selected for the first release.

Escalate only if an implementation constraint would require changing account isolation, retained history/all-media policy, safe browser authorization, meaningful accessibility, first-release scope or a material recovery/maintenance risk. Routine spacing, labels, icon choices, exact responsive thresholds and equivalent safe component choices remain delegated. The [Grammers feasibility](https://github.com/SapkaLabs/TeleVault/issues/24) and [tooling/skill prerequisites](https://github.com/SapkaLabs/TeleVault/issues/26) are not resolved by this UI specification. No production code or upstream assets were imported.
