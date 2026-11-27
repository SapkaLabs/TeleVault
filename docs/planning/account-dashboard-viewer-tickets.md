# Account dashboard and Viewer implementation tickets

The [implementation backlog](https://github.com/SapkaLabs/TeleVault/issues/113) contains **68** open feature tickets for the [account dashboard and Viewer specification](../specs/account-dashboard-viewer.md). Each row links a native sub-issue with proposed acceptance criteria and a feature source. Navigation and account administration rows adapt the referenced [UI design thread](t3-thread://v2/70d033e9-41cc-4d4d-bdcf-1b21c3ac94c4/41779846-6f99-4cdb-bfc9-30a640a70204). The [public viewer guide](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/) supplies the behavioral reference. Native GitHub issue dependencies govern implementation sequence.

The guide’s Reading messages heading is represented by the message timeline and its content features. [Moving through time](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#moving-through-time) is represented by pinned messages, newest message, jump to date and message links. The linked access, theme and notification articles clarify behaviors mentioned on the requested page. Docker export commands are excluded. TeleVault specifies its own maintenance jobs, configuration, access and native file actions for features whose upstream examples use environment variables or commands.

Each ticket names the skills for its implementation area and its focused Tier 1 check. Checks that need real Telegram, a device, a bench, or a scale workload stay in the separate verification tiers described in the [Viewer specification](../specs/account-dashboard-viewer.md#verification-and-handoff). The first integrated Viewer increment includes a launchable Windows build. The [existing one-account walkthrough](https://github.com/SapkaLabs/TeleVault/issues/40) tracks the owner's real Telegram sign-in.

## Dashboard, Configuration and navigation

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Account dashboard | [Create the all-accounts dashboard](https://github.com/SapkaLabs/TeleVault/issues/116) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) · [Archive status](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#archive-status) |
| Dashboard drill-down | [Show per-account capture work on the dashboard](https://github.com/SapkaLabs/TeleVault/issues/117) | [Archive status](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#archive-status) |
| Account management | [Manage Telegram accounts from Configuration](https://github.com/SapkaLabs/TeleVault/issues/118) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) |
| Browser routes | [Implement account-scoped Viewer routes and browser history](https://github.com/SapkaLabs/TeleVault/issues/119) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) · [Message links](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#links-to-a-message) |
| Dark Afterhours appearance | Apply the sole theme defined in the [Viewer specification](../specs/account-dashboard-viewer.md#explicit-requirements). [Original theme ticket](https://github.com/SapkaLabs/TeleVault/issues/120) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) · [On a phone](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#on-a-phone) |

## Viewer shell, chat list and reading

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Viewer layout | [Build the resizable three-pane account Viewer](https://github.com/SapkaLabs/TeleVault/issues/121) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) |
| Timezone | [Apply one display time zone throughout the Viewer](https://github.com/SapkaLabs/TeleVault/issues/122) | [Layout](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#layout) · [Jump to a date](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-a-date) · [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Folders | [Display Telegram folder tabs](https://github.com/SapkaLabs/TeleVault/issues/123) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) |
| Archived chats | [Browse Telegram Archived Chats separately](https://github.com/SapkaLabs/TeleVault/issues/124) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) |
| Chat list | [Page the chat list and show accurate conversation previews](https://github.com/SapkaLabs/TeleVault/issues/125) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) |
| Account provenance | [Identify account provenance in chat and message views](https://github.com/SapkaLabs/TeleVault/issues/126) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Live and freshness | [Show archive freshness and apply live Viewer updates](https://github.com/SapkaLabs/TeleVault/issues/127) | [Chat list](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#chat-list) · [Newest message](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-the-newest-message) · [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Archive search | [Search chats and messages within an account archive](https://github.com/SapkaLabs/TeleVault/issues/128) | [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) |
| Chat search | [Search inside the current chat](https://github.com/SapkaLabs/TeleVault/issues/129) | [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) |
| Telegram links | [Resolve pasted Telegram message links in the archive](https://github.com/SapkaLabs/TeleVault/issues/130) | [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) |
| Message timeline | [Render grouped, read-only conversations](https://github.com/SapkaLabs/TeleVault/issues/131) | [Reading messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reading-messages) |
| Formatted text | [Render Telegram text entities, links and spoilers](https://github.com/SapkaLabs/TeleVault/issues/132) | [Text](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#text) |
| Hashtag and cashtag search | [Explore hashtags and cashtags across allowed scopes](https://github.com/SapkaLabs/TeleVault/issues/133) | [Text](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#text) |
| Replies | [Show reply quotes and jump to the original](https://github.com/SapkaLabs/TeleVault/issues/134) | [Replies and forwards](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#replies-and-forwards) |
| Forwards | [Show forwarded sources and navigate to captured originals](https://github.com/SapkaLabs/TeleVault/issues/135) | [Replies and forwards](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#replies-and-forwards) |

## Media, rich messages and repair

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Albums | [Group archived photos and videos into albums](https://github.com/SapkaLabs/TeleVault/issues/136) | [Albums](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#albums) |
| Inline media | [Render photos, videos and GIFs without layout shifts](https://github.com/SapkaLabs/TeleVault/issues/137) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Round videos | [Play archived round video messages in place](https://github.com/SapkaLabs/TeleVault/issues/138) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) |
| Stickers | [Render static, animated and video stickers](https://github.com/SapkaLabs/TeleVault/issues/139) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Polls and quizzes | [Show captured poll and quiz results over time](https://github.com/SapkaLabs/TeleVault/issues/140) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |
| Locations and contacts | [Render captured locations, venues and contacts](https://github.com/SapkaLabs/TeleVault/issues/141) | [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |
| Special media | [Identify dice, invoices, stories, giveaways and games](https://github.com/SapkaLabs/TeleVault/issues/142) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Link previews | [Show archived link-preview cards and revisions](https://github.com/SapkaLabs/TeleVault/issues/143) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) |
| Media availability | [Explain missing, filtered and unavailable media](https://github.com/SapkaLabs/TeleVault/issues/144) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |
| Transcripts | [Read and find authorized media transcripts](https://github.com/SapkaLabs/TeleVault/issues/145) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) · [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |
| Archived detail recovery | [Recover details for older archived messages](https://github.com/SapkaLabs/TeleVault/issues/180) | [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) · [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Media metadata repair | [Verify retained files and repair missing media dimensions](https://github.com/SapkaLabs/TeleVault/issues/181) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) |
| Map capture | [Retain Telegram map images with location observations](https://github.com/SapkaLabs/TeleVault/issues/182) | [Locations and contacts](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#locations-and-contacts) |

## Captured history and timeline navigation

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Reactions | [Show current reaction counts and custom emoji](https://github.com/SapkaLabs/TeleVault/issues/146) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Withdrawn reactions | [Retain and disclose withdrawn reaction counts](https://github.com/SapkaLabs/TeleVault/issues/147) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) · [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |
| Edit preview | [Mark edits and preview the preceding version](https://github.com/SapkaLabs/TeleVault/issues/148) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Edit history | [Show captured text and media revisions side by side](https://github.com/SapkaLabs/TeleVault/issues/149) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Edited messages | [Filter a chat to edited messages](https://github.com/SapkaLabs/TeleVault/issues/150) | [Reactions, edits and deletions](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#reactions-edits-and-deletions) |
| Deleted messages | [Fold and expand messages deleted in Telegram](https://github.com/SapkaLabs/TeleVault/issues/151) | [Deleted messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#deleted-messages) |
| Deleted-only filter | [Filter a chat to messages deleted in Telegram](https://github.com/SapkaLabs/TeleVault/issues/152) | [Deleted messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#deleted-messages) |
| Service messages | [Show Telegram service events and chat migration](https://github.com/SapkaLabs/TeleVault/issues/153) | [Service messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#service-messages) |
| Pinned messages | [Browse current and older pinned messages](https://github.com/SapkaLabs/TeleVault/issues/154) | [Pinned messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#pinned-messages) |
| Newest message | [Return to the newest message and show unseen arrivals](https://github.com/SapkaLabs/TeleVault/issues/155) | [Newest message](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-the-newest-message) |
| Date navigation | [Jump to dates and the oldest retained message](https://github.com/SapkaLabs/TeleVault/issues/156) | [Jump to a date](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#jump-to-a-date) |
| Message links | [Copy stable links to archived messages](https://github.com/SapkaLabs/TeleVault/issues/157) | [Message links](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#links-to-a-message) |
| Forum topics | [Browse Telegram forums by topic](https://github.com/SapkaLabs/TeleVault/issues/158) | [Forum topics](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#forum-topics) |

## Context panels and change feeds

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Shared media | [Browse a paginated shared-media gallery](https://github.com/SapkaLabs/TeleVault/issues/159) | [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) |
| Lightbox | [Open archived media in a keyboard-accessible lightbox](https://github.com/SapkaLabs/TeleVault/issues/160) | [Media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#media) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Chat information | [Show chat, topic and sender information](https://github.com/SapkaLabs/TeleVault/issues/161) | [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) · [Service messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#service-messages) |
| Profile photos | [Browse earlier captured profile photos](https://github.com/SapkaLabs/TeleVault/issues/162) | [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Message information | [Inspect message provenance and file metadata](https://github.com/SapkaLabs/TeleVault/issues/163) | [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) |
| Local file actions | [Open or reveal retained files on the local desktop](https://github.com/SapkaLabs/TeleVault/issues/164) | [Open and Show in folder](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#open-and-show-in-folder) |
| Audio player | [Keep one persistent player for archived audio](https://github.com/SapkaLabs/TeleVault/issues/165) | [Audio player](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#audio-player) |
| Change feed | [Browse recent captured changes across an account](https://github.com/SapkaLabs/TeleVault/issues/166) | [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |
| Chat change feed | [Open the captured change feed for one chat](https://github.com/SapkaLabs/TeleVault/issues/167) | [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) |

## Exports, menus and operating the Viewer

| Feature | Implementation ticket | Guide section |
| --- | --- | --- |
| Export dialog | [Choose a chat export format and date range in the Viewer](https://github.com/SapkaLabs/TeleVault/issues/168) | [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| JSON export | [Download captured chat data as JSON](https://github.com/SapkaLabs/TeleVault/issues/169) | [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Offline HTML export | [Download a self-contained offline HTML chat ZIP](https://github.com/SapkaLabs/TeleVault/issues/170) | [Export as HTML](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-as-html) |
| Native chat export | [Export a chat from a native maintenance command](https://github.com/SapkaLabs/TeleVault/issues/183) | [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) · [Native command](https://geiserx.github.io/Telegram-Archive/reference/cli/#export-chat) |
| Main and action menus | [Wire Viewer menus and archive controls](https://github.com/SapkaLabs/TeleVault/issues/171) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) · [Deleted messages](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#deleted-messages) · [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Statistics | [Show scoped archive statistics and refresh status](https://github.com/SapkaLabs/TeleVault/issues/172) | [Statistics](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#statistics) |
| Archive status | [Expose capture, processing, memory and storage status](https://github.com/SapkaLabs/TeleVault/issues/173) | [Archive status](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#archive-status) · [Statistics](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#statistics) |
| Mobile Viewer | [Adapt the Viewer to narrow screens and touch](https://github.com/SapkaLabs/TeleVault/issues/174) | [On a phone](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#on-a-phone) |
| Install as app | [Make the Viewer installable in supported browsers](https://github.com/SapkaLabs/TeleVault/issues/175) | [Install as an app](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#install-as-an-app) |
| Keyboard and focus | [Implement Viewer keyboard shortcuts and focus behavior](https://github.com/SapkaLabs/TeleVault/issues/176) | [Keyboard](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#keyboard) |
| Reader grants | [Enforce Viewer and no-download access consistently](https://github.com/SapkaLabs/TeleVault/issues/177) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) · [Search](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#search) · [Info panel](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#info-panel) · [Shared media](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#shared-media) · [Audio player](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#audio-player) · [What changed](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#what-changed) · [Export a chat](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#export-a-chat) |
| Notifications | [Provide scoped Viewer notification controls](https://github.com/SapkaLabs/TeleVault/issues/178) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) |
| Wallpaper | [Customize the Viewer wallpaper](https://github.com/SapkaLabs/TeleVault/issues/179) | [Main menu](https://geiserx.github.io/Telegram-Archive/viewer/using-the-viewer/#main-menu) |

## Wayfinder decisions

The [TeleVault Wayfinder map](https://github.com/SapkaLabs/TeleVault/issues/1) has two new open decision tickets.

- [Choose account Viewer sharing and download restrictions](https://github.com/SapkaLabs/TeleVault/issues/114) precedes the final remote Viewer/share-link permissions implementation. Local authorization can use the existing principal model.
- [Choose Viewer export consistency and size limits](https://github.com/SapkaLabs/TeleVault/issues/115) precedes generating JSON and HTML archives. The export dialog and route can be developed independently.

## Source adaptations

| Reference behavior | TeleVault behavior |
| --- | --- |
| The upstream viewer can put several accounts in one chat list. | Home aggregates operational activity. Each Viewer and its search/change feed use one account archive. |
| The upstream guide uses query-based message links. | TeleVault uses dashboard, account, chat, topic and message routes, with existing supported bookmarks preserved. |
| The upstream guide describes hard source-deletion mode. | TeleVault retains observed source deletion and prior message/media history. Confirmed archive deletion is a separate account management action. |
| The upstream local file action uses configurable commands. | TeleVault uses narrow native open/reveal actions under the authorized local desktop principal. |
| Upstream settings use its environment variables and separate maintenance utilities. | Implement equivalent user-facing behavior through TeleVault configuration, scoped services and archive work. |
| The guide shows browser export and a command-line alternative. | Provide browser JSON and offline HTML ZIP downloads and a native maintenance command using the same formats. Docker-specific export commands are excluded. |
