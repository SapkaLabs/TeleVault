# Account dashboard and Viewer implementation tickets

> Historical record. Use [OpenSpec](../../openspec/README.md) for current status and instructions.

The [implementation backlog](../../openspec/history/issues/113.md) originally contained **68** feature tickets for the [account dashboard and Viewer specification](../specs/account-dashboard-viewer.md). Each row links a native sub-issue with proposed acceptance criteria and a feature source. Navigation and account administration rows adapt the referenced [UI design thread](t3-thread://v2/70d033e9-41cc-4d4d-bdcf-1b21c3ac94c4/41779846-6f99-4cdb-bfc9-30a640a70204). The [public viewer guide](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/) supplies the behavioral reference. The imported records preserve the original dependencies.

The guide’s Reading messages heading is represented by the message timeline and its content features. [Moving through time](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#moving-through-time) is represented by pinned messages, newest message, jump to date and message links. The linked access, theme and notification articles clarify behaviors mentioned on the requested page. Docker export commands are excluded. TeleVault specifies its own maintenance jobs, configuration, access and native file actions for features whose upstream examples use environment variables or commands.

Each ticket names the skills for its implementation area and its focused Tier 1 check. Checks that need real Telegram, a device, a bench, or a scale workload stay in the separate verification tiers described in the [Viewer specification](../specs/account-dashboard-viewer.md#verification-and-handoff). The first integrated Viewer increment includes a launchable Windows build. The [existing one-account walkthrough](../../openspec/history/issues/40.md) tracks the owner's real Telegram sign-in.

## Dashboard, Configuration and navigation

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Account dashboard | [Create the all-accounts dashboard](../../openspec/history/issues/116.md) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) · [Archive status](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#archive-status) |
| Dashboard drill-down | [Show per-account capture work on the dashboard](../../openspec/history/issues/117.md) | [Archive status](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#archive-status) |
| Account management | [Manage Telegram accounts from Configuration](../../openspec/history/issues/118.md) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) |
| Browser routes | [Implement account-scoped Viewer routes and browser history](../../openspec/history/issues/119.md) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) · [Message links](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#links-to-a-message) |
| Dark Afterhours appearance | Apply the sole theme defined in the [Viewer specification](../specs/account-dashboard-viewer.md#explicit-requirements). [Original theme ticket](../../openspec/history/issues/120.md) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) · [On a phone](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#on-a-phone) |

## Viewer shell, chat list and reading

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Viewer layout | [Build the resizable three-pane account Viewer](../../openspec/history/issues/121.md) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) |
| Timezone | [Apply one display time zone throughout the Viewer](../../openspec/history/issues/122.md) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) · [Jump to a date](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-a-date) · [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Folders | [Display Telegram folder tabs](../../openspec/history/issues/123.md) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) |
| Archived chats | [Browse Telegram Archived Chats separately](../../openspec/history/issues/124.md) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) |
| Chat list | [Page the chat list and show accurate conversation previews](../../openspec/history/issues/125.md) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) |
| Account provenance | [Identify account provenance in chat and message views](../../openspec/history/issues/126.md) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Live and freshness | [Show archive freshness and apply live Viewer updates](../../openspec/history/issues/127.md) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) · [Newest message](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-the-newest-message) · [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Archive search | [Search chats and messages within an account archive](../../openspec/history/issues/128.md) | [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) |
| Chat search | [Search inside the current chat](../../openspec/history/issues/129.md) | [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) |
| Telegram links | [Resolve pasted Telegram message links in the archive](../../openspec/history/issues/130.md) | [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) |
| Message timeline | [Render grouped, read-only conversations](../../openspec/history/issues/131.md) | [Reading messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reading-messages) |
| Formatted text | [Render Telegram text entities, links and spoilers](../../openspec/history/issues/132.md) | [Text](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#text) |
| Hashtag and cashtag search | [Explore hashtags and cashtags across allowed scopes](../../openspec/history/issues/133.md) | [Text](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#text) |
| Replies | [Show reply quotes and jump to the original](../../openspec/history/issues/134.md) | [Replies and forwards](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#replies-and-forwards) |
| Forwards | [Show forwarded sources and navigate to captured originals](../../openspec/history/issues/135.md) | [Replies and forwards](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#replies-and-forwards) |

## Media, rich messages and repair

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Albums | [Group archived photos and videos into albums](../../openspec/history/issues/136.md) | [Albums](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#albums) |
| Inline media | [Render photos, videos and GIFs without layout shifts](../../openspec/history/issues/137.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Round videos | [Play archived round video messages in place](../../openspec/history/issues/138.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) |
| Stickers | [Render static, animated and video stickers](../../openspec/history/issues/139.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Polls and quizzes | [Show captured poll and quiz results over time](../../openspec/history/issues/140.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |
| Locations and contacts | [Render captured locations, venues and contacts](../../openspec/history/issues/141.md) | [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |
| Special media | [Identify dice, invoices, stories, giveaways and games](../../openspec/history/issues/142.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Link previews | [Show archived link-preview cards and revisions](../../openspec/history/issues/143.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Media availability | [Explain missing, filtered and unavailable media](../../openspec/history/issues/144.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |
| Transcripts | [Read and find authorized media transcripts](../../openspec/history/issues/145.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) · [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |
| Archived detail recovery | [Recover details for older archived messages](../../openspec/history/issues/180.md) | [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) · [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Media metadata repair | [Verify retained files and repair missing media dimensions](../../openspec/history/issues/181.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) |
| Map capture | [Retain Telegram map images with location observations](../../openspec/history/issues/182.md) | [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |

## Captured history and timeline navigation

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Reactions | [Show current reaction counts and custom emoji](../../openspec/history/issues/146.md) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Withdrawn reactions | [Retain and disclose withdrawn reaction counts](../../openspec/history/issues/147.md) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) · [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |
| Edit preview | [Mark edits and preview the preceding version](../../openspec/history/issues/148.md) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Edit history | [Show captured text and media revisions side by side](../../openspec/history/issues/149.md) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Edited messages | [Filter a chat to edited messages](../../openspec/history/issues/150.md) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Deleted messages | [Fold and expand messages deleted in Telegram](../../openspec/history/issues/151.md) | [Deleted messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#deleted-messages) |
| Deleted-only filter | [Filter a chat to messages deleted in Telegram](../../openspec/history/issues/152.md) | [Deleted messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#deleted-messages) |
| Service messages | [Show Telegram service events and chat migration](../../openspec/history/issues/153.md) | [Service messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#service-messages) |
| Pinned messages | [Browse current and older pinned messages](../../openspec/history/issues/154.md) | [Pinned messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#pinned-messages) |
| Newest message | [Return to the newest message and show unseen arrivals](../../openspec/history/issues/155.md) | [Newest message](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-the-newest-message) |
| Date navigation | [Jump to dates and the oldest retained message](../../openspec/history/issues/156.md) | [Jump to a date](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-a-date) |
| Message links | [Copy stable links to archived messages](../../openspec/history/issues/157.md) | [Message links](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#links-to-a-message) |
| Forum topics | [Browse Telegram forums by topic](../../openspec/history/issues/158.md) | [Forum topics](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#forum-topics) |

## Context panels and change feeds

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Shared media | [Browse a paginated shared-media gallery](../../openspec/history/issues/159.md) | [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) |
| Lightbox | [Open archived media in a keyboard-accessible lightbox](../../openspec/history/issues/160.md) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Chat information | [Show chat, topic and sender information](../../openspec/history/issues/161.md) | [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) · [Service messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#service-messages) |
| Profile photos | [Browse earlier captured profile photos](../../openspec/history/issues/162.md) | [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Message information | [Inspect message provenance and file metadata](../../openspec/history/issues/163.md) | [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Local file actions | [Open or reveal retained files on the local desktop](../../openspec/history/issues/164.md) | [Open and Show in folder](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#open-and-show-in-folder) |
| Audio player | [Keep one persistent player for archived audio](../../openspec/history/issues/165.md) | [Audio player](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#audio-player) |
| Change feed | [Browse recent captured changes across an account](../../openspec/history/issues/166.md) | [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |
| Chat change feed | [Open the captured change feed for one chat](../../openspec/history/issues/167.md) | [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |

## Exports, menus and operating the Viewer

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Export dialog | [Choose a chat export format and date range in the Viewer](../../openspec/history/issues/168.md) | [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| JSON export | [Download captured chat data as JSON](../../openspec/history/issues/169.md) | [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Offline HTML export | [Download a self-contained offline HTML chat ZIP](../../openspec/history/issues/170.md) | [Export as HTML](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-as-html) |
| Native chat export | [Export a chat from a native maintenance command](../../openspec/history/issues/183.md) | [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) · [Native command](https://geiserx.github.io/Telegram-Archive/reference/cli/#export-chat) |
| Main and action menus | [Wire Viewer menus and archive controls](../../openspec/history/issues/171.md) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) · [Deleted messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#deleted-messages) · [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Statistics | [Show scoped archive statistics and refresh status](../../openspec/history/issues/172.md) | [Statistics](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#statistics) |
| Archive status | [Expose capture, processing, memory and storage status](../../openspec/history/issues/173.md) | [Archive status](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#archive-status) · [Statistics](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#statistics) |
| Mobile Viewer | [Adapt the Viewer to narrow screens and touch](../../openspec/history/issues/174.md) | [On a phone](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#on-a-phone) |
| Install as app | [Make the Viewer installable in supported browsers](../../openspec/history/issues/175.md) | [Install as an app](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#install-as-an-app) |
| Keyboard and focus | [Implement Viewer keyboard shortcuts and focus behavior](../../openspec/history/issues/176.md) | [Keyboard](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#keyboard) |
| Reader grants | [Enforce Viewer and no-download access consistently](../../openspec/history/issues/177.md) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) · [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) · [Audio player](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#audio-player) · [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) · [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Notifications | [Provide scoped Viewer notification controls](../../openspec/history/issues/178.md) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) |
| Wallpaper | [Customize the Viewer wallpaper](../../openspec/history/issues/179.md) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) |

## Wayfinder decisions

The [TeleVault Wayfinder map](../../openspec/history/issues/1.md) has two new open decision tickets.

- [Choose account Viewer sharing and download restrictions](../../openspec/history/issues/114.md) precedes the final remote Viewer/share-link permissions implementation. Local authorization can use the existing principal model.
- [Choose Viewer export consistency and size limits](../../openspec/history/issues/115.md) precedes generating JSON and HTML archives. The export dialog and route can be developed independently.

## Source adaptations

| Reference behavior | TeleVault behavior |
| --- | --- |
| The upstream viewer can put several accounts in one chat list. | Home aggregates operational activity. Each Viewer and its search/change feed use one account archive. |
| The upstream guide uses query-based message links. | TeleVault uses dashboard, account, chat, topic and message routes, with existing supported bookmarks preserved. |
| The upstream guide describes hard source-deletion mode. | TeleVault retains observed source deletion and prior message/media history. Confirmed archive deletion is a separate account management action. |
| The upstream local file action uses configurable commands. | TeleVault uses narrow native open/reveal actions under the authorized local desktop principal. |
| Upstream settings use its environment variables and separate maintenance utilities. | Implement equivalent user-facing behavior through TeleVault configuration, scoped services and archive work. |
| The guide shows browser export and a command-line alternative. | Provide browser JSON and offline HTML ZIP downloads and a native maintenance command using the same formats. Docker-specific export commands are excluded. |
