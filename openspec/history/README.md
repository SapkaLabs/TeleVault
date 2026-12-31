# Issue history

This is the 2026-12-31 migration record. The [OpenSpec index](../README.md) tracks current work. Historical instructions and unchecked boxes below are evidence only. The original tracker contained 164 closed and 59 open issues. Reconciliation closed 16 more. One prior closure was marked not planned.

## Reconciled on main

- [#197](issues/197.md) The Viewer uses counts and incomplete backup totals for the server-bound selection. The later owner direction permits aggregate review.
- [#198](issues/198.md) Supergroup cleanup rechecks authorship and membership. Interrupted batches reconcile submitted IDs only.
- [#199](issues/199.md) Basic groups use the updated confirmation flow. The isolation suite covers loss of membership before sending.
- [#206](issues/206.md) ArchiveOperations.Capture suppresses repeated reconciliation inputs while preserving other effects of each commit.
- [#208](issues/208.md) ArchiveOperations.Retention prunes per-account and overall coverage histories while preserving gap warnings.
- [#209](issues/209.md) Routine reconciliation is bounded to three pages. Deeper recovery remains separate. Performance measurements are pending.
- [#221](issues/221.md) The Download and Archive query services have separate contracts. All six decision children are resolved.
- [#237](issues/237.md) The recovery loop and dashboard implement saved-session recovery, bounded retries and contact reporting.
- [#242](issues/242.md) TelegramAccounts.CaptureRecovery implements client retirement and retry handling. The dashboard separates successful contact from changes.
- [#243](issues/243.md) Migration 32 and acquisition operations persist per-revision outcomes and resume eligible items when read access returns.
- [#244](issues/244.md) Verified original sharing preserves per-attachment access. The isolation suite covers concurrent publication and corrupt data.
- [#245](issues/245.md) The inventory and startup checkpoint implement verified reassignment and cleanup. Interrupted cleanup remains a qualification case.
- [#257](issues/257.md) The single connection supports named sources and source grants. Decision 265 supersedes the original stdio setup with loopback HTTP.
- [#258](issues/258.md) The archive brief skill and evidence paging support cited comparisons of explicitly selected sources.
- [#259](issues/259.md) Tracked topics retain delivered checkpoints and recheck grants before recall. Delivery confirmation is separate from preparation.
- [#260](issues/260.md) Exact posts, links and attachment references are available through MCP. Retrieval checks source access on each read.

## Links from frozen qualification records

The original qualification evidence retains its published bytes. Use these local references in place of its retired issue URLs.

[241 qualification](../../qualification/241/README.md) · [#241](issues/241.md)

[245 qualification](../../qualification/245/README.md) · [#245](issues/245.md)

[79 qualification](../../qualification/79/README.md) · [#79](issues/79.md)

[overhaul-part5 qualification](../../qualification/overhaul-part5/README.md) · [#1](issues/1.md), [#14](issues/14.md), [#15](issues/15.md), [#19](issues/19.md), [#21](issues/21.md), [#22](issues/22.md), [#23](issues/23.md), [#27](issues/27.md), [#40](issues/40.md), [#41](issues/41.md), [#73](issues/73.md), [#86](issues/86.md), [#86 comment](issues/86.md#issuecomment-7113530903), [#87](issues/87.md), [#88](issues/88.md), [#103](issues/103.md), [#104](issues/104.md), [#105](issues/105.md), [#106](issues/106.md), [#107](issues/107.md), [#109](issues/109.md), [#110](issues/110.md)

## All 223 records

| Record | Subject | Disposition at migration |
| --- | --- | --- |
| [#1](issues/1.md) | TeleVault: route to an implementation-ready specification | Migrated |
| [#2](issues/2.md) | Choose release platforms, workload envelope and service targets | Previously closed |
| [#3](issues/3.md) | Research source-reuse and media distribution constraints | Previously closed |
| [#4](issues/4.md) | Research current Grammers and TDLib archive capabilities | Previously closed |
| [#5](issues/5.md) | Research metadata and blob durability guarantees | Previously closed |
| [#6](issues/6.md) | Choose TeleVault licensing and permitted upstream reuse | Previously closed |
| [#7](issues/7.md) | Choose workspace access, Telegram ownership and MCP permissions | Previously closed |
| [#8](issues/8.md) | Choose threat boundaries, encryption and key recovery | Previously closed |
| [#9](issues/9.md) | Choose Telegram transport and session ownership contract | Previously closed |
| [#10](issues/10.md) | Choose policy precedence, live application and retention semantics | Previously closed |
| [#11](issues/11.md) | Choose native and server metadata, search and blob implementations | Previously closed |
| [#12](issues/12.md) | Choose archive identity, observed revisions and checkpoint invariants | Previously closed |
| [#13](issues/13.md) | Choose durable jobs, committed events and replay guarantees | Previously closed |
| [#14](issues/14.md) | Choose transcode profiles and external processor contracts | Migrated |
| [#15](issues/15.md) | Choose portable export, verification and restore guarantees | Migrated |
| [#16](issues/16.md) | Choose module interfaces and deployment role boundaries | Previously closed |
| [#17](issues/17.md) | Choose staged delivery and end-to-end acceptance gates | Previously closed |
| [#18](issues/18.md) | Prototype Telegram intake checkpoints and crash-gap reporting | Previously closed |
| [#19](issues/19.md) | Choose later multi-user access and MCP client grants | Migrated |
| [#20](issues/20.md) | Prototype Windows browser authorization and local handoff | Previously closed |
| [#21](issues/21.md) | Choose later server encryption, key recovery and provider egress | Migrated |
| [#22](issues/22.md) | Choose the remote media provider and PostgreSQL conformance matrix | Migrated |
| [#23](issues/23.md) | Choose later advanced rule precedence, reprocessing and retention | Migrated |
| [#24](issues/24.md) | Prototype Grammers protected session and checkpoint seams | Previously closed |
| [#25](issues/25.md) | Choose Telegram-style reader navigation and configuration flows | Previously closed |
| [#26](issues/26.md) | Prepare Windows tooling and required skills for the Grammers experiment | Previously closed |
| [#27](issues/27.md) | Choose post-MVP platforms, deployment sizes and service targets | Migrated |
| [#28](issues/28.md) | [W1] Automate paired MVP PR closure | Previously closed |
| [#29](issues/29.md) | [W1] Launch Windows and show the first durable selected-chat message | Previously closed |
| [#30](issues/30.md) | [W2] Connect independent Telegram accounts through protected browser login | Previously closed |
| [#31](issues/31.md) | [W2] Apply named chat selection and account policy live | Previously closed |
| [#32](issues/32.md) | [W2] Capture live and backfilled Telegram observations with durable checkpoints | Previously closed |
| [#33](issues/33.md) | [W2] Recover durable jobs and replay committed browser events | Previously closed |
| [#34](issues/34.md) | [W2] Publish and serve verified retained media originals | Previously closed |
| [#35](issues/35.md) | [W2] Build the account-scoped browser reader, search and settings | Previously closed |
| [#36](issues/36.md) | [W3] Build the reproducible Windows executable folder and qualify clean launch | Previously closed |
| [#37](issues/37.md) | [W3] Qualify all six Windows browser protocol and access gates | Previously closed |
| [#38](issues/38.md) | [W3] Qualify the staged walkthrough and eight reader scenarios on Windows | Previously closed |
| [#39](issues/39.md) | [W3] Qualify crash recovery, verified drive relocation and upgrades on Windows | Previously closed |
| [#40](issues/40.md) | [W3] Qualify real Telegram interoperability with one authorized account | Migrated |
| [#41](issues/41.md) | [W3] Publish the qualified Windows MVP package, owner runbook and release record | Migrated |
| [#43](issues/43.md) | [W1 fixture] Verify hosted issue-first PR closure | Previously closed |
| [#56](issues/56.md) | [W3] Keep archive folders outside the Windows executable folder | Previously closed |
| [#57](issues/57.md) | [W3] Make the Windows reader search-error check repeatable | Previously closed |
| [#60](issues/60.md) | Decide what remains available when the desktop watcher stops | Previously closed |
| [#61](issues/61.md) | Show one control window and reopen the browser | Previously closed |
| [#62](issues/62.md) | Hide and restore TeleVault from the tray | Previously closed |
| [#63](issues/63.md) | Confirm Stop and restart the whole service | Previously closed |
| [#64](issues/64.md) | Handle Windows shutdown and qualify the packaged lifecycle | Previously closed |
| [#65](issues/65.md) | Change the archive folder from native desktop Settings | Previously closed |
| [#66](issues/66.md) | Generate and integrate the TeleVault Windows app icon | Previously closed |
| [#73](issues/73.md) | Qualify live Telegram account independence with two accounts after the Windows MVP | Migrated |
| [#74](issues/74.md) | Select the Windows diagnostic logging framework and retention policy implementation | Previously closed |
| [#75](issues/75.md) | Choose how development TRACE logging behaves at its disk limit | Previously closed |
| [#76](issues/76.md) | Qualify a .NET file writer for Windows diagnostic retention | Previously closed |
| [#78](issues/78.md) | Qualify a .NET Telegram client at the archive commit boundary | Previously closed |
| [#79](issues/79.md) | Build the framework-dependent .NET 11 archive worker and desktop host | Previously closed |
| [#80](issues/80.md) | Port the archive writer and verified local media store to .NET | Previously closed |
| [#81](issues/81.md) | Port Telegram account login, protected sessions and capture to .NET | Previously closed |
| [#82](issues/82.md) | Port recoverable jobs, original media downloads and reader replay to .NET | Previously closed |
| [#83](issues/83.md) | Serve the existing browser reader and administration from ASP.NET Core | Previously closed |
| [#84](issues/84.md) | Restore Windows 11 desktop controls, archive moves and orderly shutdown | Previously closed |
| [#85](issues/85.md) | Implement correlated .NET diagnostics with live GUI and CLI level controls | Previously closed |
| [#86](issues/86.md) | Qualify the .NET Windows 11 desktop against the Rust parity reference | Migrated |
| [#87](issues/87.md) | Run the shared worker as a headless service with the existing web admin | Migrated |
| [#88](issues/88.md) | Add PostgreSQL metadata and independently deployed media storage | Migrated |
| [#103](issues/103.md) | Qualify the TeleVault macOS desktop after the Windows MVP | Migrated |
| [#104](issues/104.md) | Qualify the TeleVault Linux desktop after the Windows MVP | Migrated |
| [#105](issues/105.md) | Replace retired Rust-fixture browser checks with Windows .NET qualification | Migrated |
| [#106](issues/106.md) | Run production-duration diagnostics and live UTC rollover after the Windows MVP | Migrated |
| [#107](issues/107.md) | Investigate intermittent diagnostic threshold probe startup timeout | Migrated |
| [#109](issues/109.md) | Complete native Part 5 performance checks and investigate the intermittent scale setup timeout | Migrated |
| [#110](issues/110.md) | Verify reader connection recovery after an oversized request | Migrated |
| [#112](issues/112.md) | Support browser password saving and autofill for administrator sign-in | Migrated |
| [#113](issues/113.md) | Deliver the TeleVault account dashboard and Telegram archive Viewer | Previously closed |
| [#114](issues/114.md) | Choose account Viewer sharing and download restrictions | Migrated |
| [#115](issues/115.md) | Choose Viewer export consistency and size limits | Previously closed |
| [#116](issues/116.md) | Create the all-accounts dashboard | Previously closed |
| [#117](issues/117.md) | Show per-account capture work on the dashboard | Previously closed |
| [#118](issues/118.md) | Manage Telegram accounts from Configuration | Previously closed |
| [#119](issues/119.md) | Implement account-scoped Viewer routes and browser history | Previously closed |
| [#120](issues/120.md) | Deliver Afterhours dark and light themes | Previously closed |
| [#121](issues/121.md) | Build the resizable three-pane account Viewer | Previously closed |
| [#122](issues/122.md) | Apply one display time zone throughout the Viewer | Previously closed |
| [#123](issues/123.md) | Display Telegram folder tabs | Previously closed |
| [#124](issues/124.md) | Browse Telegram Archived Chats separately | Previously closed |
| [#125](issues/125.md) | Page the chat list and show accurate conversation previews | Previously closed |
| [#126](issues/126.md) | Identify account provenance in chat and message views | Previously closed |
| [#127](issues/127.md) | Show archive freshness and apply live Viewer updates | Previously closed |
| [#128](issues/128.md) | Search chats and messages within an account archive | Previously closed |
| [#129](issues/129.md) | Search inside the current chat | Previously closed |
| [#130](issues/130.md) | Resolve pasted Telegram message links in the archive | Previously closed |
| [#131](issues/131.md) | Render grouped, read-only conversations | Previously closed |
| [#132](issues/132.md) | Render Telegram text entities, links and spoilers | Previously closed |
| [#133](issues/133.md) | Explore hashtags and cashtags across allowed scopes | Previously closed |
| [#134](issues/134.md) | Show reply quotes and jump to the original | Previously closed |
| [#135](issues/135.md) | Show forwarded sources and navigate to captured originals | Previously closed |
| [#136](issues/136.md) | Group archived photos and videos into albums | Previously closed |
| [#137](issues/137.md) | Render photos, videos and GIFs without layout shifts | Previously closed |
| [#138](issues/138.md) | Play archived round video messages in place | Previously closed |
| [#139](issues/139.md) | Render static, animated and video stickers | Previously closed |
| [#140](issues/140.md) | Show captured poll and quiz results over time | Previously closed |
| [#141](issues/141.md) | Render captured locations, venues and contacts | Previously closed |
| [#142](issues/142.md) | Identify dice, invoices, stories, giveaways and games | Previously closed |
| [#143](issues/143.md) | Show archived link-preview cards and revisions | Previously closed |
| [#144](issues/144.md) | Explain missing, filtered and unavailable media | Previously closed |
| [#145](issues/145.md) | Read and find authorized media transcripts | Previously closed |
| [#146](issues/146.md) | Show current reaction counts and custom emoji | Previously closed |
| [#147](issues/147.md) | Retain and disclose withdrawn reaction counts | Previously closed |
| [#148](issues/148.md) | Mark edits and preview the preceding version | Previously closed |
| [#149](issues/149.md) | Show captured text and media revisions side by side | Previously closed |
| [#150](issues/150.md) | Filter a chat to edited messages | Previously closed |
| [#151](issues/151.md) | Fold and expand messages deleted in Telegram | Previously closed |
| [#152](issues/152.md) | Filter a chat to messages deleted in Telegram | Previously closed |
| [#153](issues/153.md) | Show Telegram service events and chat migration | Previously closed |
| [#154](issues/154.md) | Browse current and older pinned messages | Previously closed |
| [#155](issues/155.md) | Return to the newest message and show unseen arrivals | Previously closed |
| [#156](issues/156.md) | Jump to dates and the oldest retained message | Previously closed |
| [#157](issues/157.md) | Copy stable links to archived messages | Previously closed |
| [#158](issues/158.md) | Browse Telegram forums by topic | Previously closed |
| [#159](issues/159.md) | Browse a paginated shared-media gallery | Previously closed |
| [#160](issues/160.md) | Open archived media in a keyboard-accessible lightbox | Previously closed |
| [#161](issues/161.md) | Show chat, topic and sender information | Previously closed |
| [#162](issues/162.md) | Browse earlier captured profile photos | Previously closed |
| [#163](issues/163.md) | Inspect message provenance and file metadata | Previously closed |
| [#164](issues/164.md) | Open or reveal retained files on the local desktop | Previously closed |
| [#165](issues/165.md) | Keep one persistent player for archived audio | Previously closed |
| [#166](issues/166.md) | Browse recent captured changes across an account | Previously closed |
| [#167](issues/167.md) | Open the captured change feed for one chat | Previously closed |
| [#168](issues/168.md) | Choose a chat export format and date range in the Viewer | Previously closed |
| [#169](issues/169.md) | Download captured chat data as JSON | Previously closed |
| [#170](issues/170.md) | Download a self-contained offline HTML chat ZIP | Previously closed |
| [#171](issues/171.md) | Wire Viewer menus and archive controls | Previously closed |
| [#172](issues/172.md) | Show scoped archive statistics and refresh status | Previously closed |
| [#173](issues/173.md) | Expose capture, processing, memory and storage status | Previously closed |
| [#174](issues/174.md) | Adapt the Viewer to narrow screens and touch | Previously closed |
| [#175](issues/175.md) | Make the Viewer installable in supported browsers | Previously closed |
| [#176](issues/176.md) | Implement Viewer keyboard shortcuts and focus behavior | Previously closed |
| [#177](issues/177.md) | Enforce Viewer and no-download access consistently | Previously closed |
| [#178](issues/178.md) | Provide scoped Viewer notification controls | Previously closed |
| [#179](issues/179.md) | Customize the Viewer wallpaper | Previously closed |
| [#180](issues/180.md) | Recover details for older archived messages | Previously closed |
| [#181](issues/181.md) | Verify retained files and repair missing media dimensions | Previously closed |
| [#182](issues/182.md) | Retain Telegram map images with location observations | Previously closed |
| [#183](issues/183.md) | Export a chat from a native maintenance command | Previously closed |
| [#185](issues/185.md) | Choose local named readers and no-download Viewer access | Previously closed |
| [#186](issues/186.md) | TeleVault: group member and profile history and own-message removal | Migrated |
| [#187](issues/187.md) | Verify Telegram group roster and profile visibility | Previously closed |
| [#188](issues/188.md) | Choose which group members and visible profiles TeleVault backs up | Previously closed |
| [#189](issues/189.md) | Choose how membership and profile changes are retained | Previously closed |
| [#190](issues/190.md) | Choose the target and time rules for own-message removal | Migrated |
| [#191](issues/191.md) | Choose who can authorize and confirm own-message removal | Migrated |
| [#192](issues/192.md) | Choose archive preflight and recovery for own-message removal | Migrated |
| [#193](issues/193.md) | Verify Telegram support for removing an account’s own group messages | Previously closed |
| [#194](issues/194.md) | Show profiles captured from group messages | Previously closed |
| [#195](issues/195.md) | Add visible group members to the profile table | Previously closed |
| [#196](issues/196.md) | Show membership and profile change history | Previously closed |
| [#197](issues/197.md) | Preview own-message removal and show missing backups | Implemented |
| [#198](issues/198.md) | Remove confirmed own messages from a supergroup | Implemented |
| [#199](issues/199.md) | Support the same removal flow in basic groups | Implemented |
| [#200](issues/200.md) | TeleVault: speed up verified media backfill | Migrated |
| [#201](issues/201.md) | Establish a comparable media backfill baseline | Migrated |
| [#202](issues/202.md) | Choose the success target for verified media backfill | Migrated |
| [#203](issues/203.md) | Choose when the media scheduler should start its next step | Migrated |
| [#204](issues/204.md) | Compare media scheduling and downloads with Telegram clients | Previously closed |
| [#205](issues/205.md) | TeleVault: minimize permanent archive metadata | Migrated |
| [#206](issues/206.md) | Choose which capture input receipts are worth keeping | Implemented |
| [#207](issues/207.md) | Choose what survives after archive work finishes | Previously closed |
| [#208](issues/208.md) | Choose the minimum useful capture coverage history | Implemented |
| [#209](issues/209.md) | Choose how much history periodic reconciliation should revisit | Implemented |
| [#210](issues/210.md) | Define how to prove and apply archive metadata cleanup | Migrated |
| [#211](issues/211.md) | Stop persisting repeated reconciliation inputs | Previously closed |
| [#212](issues/212.md) | Retain media records and expire finished archive work | Previously closed |
| [#213](issues/213.md) | Bound coverage history and preserve current warnings | Previously closed |
| [#214](issues/214.md) | Bound routine reconciliation and preserve deeper recovery | Previously closed |
| [#215](issues/215.md) | Prepare the archive metadata retention migration and verification | Previously closed |
| [#217](issues/217.md) | TeleVault: verify the archive database before starting capture | Migrated |
| [#218](issues/218.md) | Choose the SQLite startup verification contract | Previously closed |
| [#219](issues/219.md) | Choose how the browser shows database startup progress | Migrated |
| [#220](issues/220.md) | Choose readiness, retry and failure behavior for database startup | Migrated |
| [#221](issues/221.md) | TeleVault: isolate download reporting and archive queries | Implemented |
| [#222](issues/222.md) | Choose what the Download service owns and publishes | Previously closed |
| [#223](issues/223.md) | Choose what the Archive query service reads and holds in memory | Previously closed |
| [#224](issues/224.md) | Choose how download agents report across process boundaries | Previously closed |
| [#225](issues/225.md) | Choose how archive queries stay isolated from capture and downloads | Previously closed |
| [#226](issues/226.md) | Choose the rollout and acceptance gates for service-owned reads and reporting | Previously closed |
| [#227](issues/227.md) | Choose how future media workers report and publish results | Previously closed |
| [#228](issues/228.md) | Show Download service status on the dashboard | Previously closed |
| [#229](issues/229.md) | Serve Viewer metadata through the Archive query service | Previously closed |
| [#230](issues/230.md) | Serve archive search through the isolated query service | Previously closed |
| [#231](issues/231.md) | Keep download status correct across an agent reconnect | Previously closed |
| [#232](issues/232.md) | Publish and find a synthetic transcript | Previously closed |
| [#233](issues/233.md) | Publish a synthetic compressed copy and show verified savings | Previously closed |
| [#234](issues/234.md) | Qualify the Windows cutover to service-owned reads | Previously closed |
| [#236](issues/236.md) | Plan capture recovery and trustworthy media availability | Migrated |
| [#237](issues/237.md) | Choose how capture recovers and reports a stalled Telegram connection | Implemented |
| [#238](issues/238.md) | Choose what Telegram evidence a media revision can retain | Previously closed |
| [#239](issues/239.md) | Choose how the database redesign migrates old failures and exposes the next action | Migrated |
| [#240](issues/240.md) | Share verified media files while preserving per-chat compression choices | Previously closed |
| [#241](issues/241.md) | Verify retention and cleanup after upgrading an existing archive | Migrated |
| [#242](issues/242.md) | Recover stalled Telegram capture and report the next retry | Implemented |
| [#243](issues/243.md) | Persist media download outcomes and resume items when chat access returns | Implemented |
| [#244](issues/244.md) | Share verified original files across chats within one account | Implemented |
| [#245](issues/245.md) | Consolidate duplicate originals already stored on disk | Implemented |
| [#247](issues/247.md) | Define TeleVault's local MCP interface for the archive | Migrated |
| [#248](issues/248.md) | Choose how the assistant should work with archived chats | Previously closed |
| [#249](issues/249.md) | Establish how ChatGPT Desktop can reach MCP on the archive PC | Previously closed |
| [#250](issues/250.md) | Establish which MCP file results ChatGPT Desktop can actually read | Previously closed |
| [#251](issues/251.md) | Choose the read grant for selected chats and attachments | Previously closed |
| [#252](issues/252.md) | Test an archive question that depends on an original attachment | Closed as not planned |
| [#253](issues/253.md) | Choose how the assistant remembers an earlier answer for a follow-up | Previously closed |
| [#254](issues/254.md) | Choose how scheduled archive briefings should work | Previously closed |
| [#255](issues/255.md) | Establish how a requested morning brief can run against the archive PC | Previously closed |
| [#256](issues/256.md) | Test private delivery of a scheduled archive brief | Migrated |
| [#257](issues/257.md) | Expose named archive sources through one user-authenticated MCP connection | Implemented |
| [#258](issues/258.md) | Compare named archive connections and produce an on-demand brief | Implemented |
| [#259](issues/259.md) | Track an archive topic and explain changes since the previous answer | Implemented |
| [#260](issues/260.md) | Serve archived post text and linked media through a named source | Implemented |
| [#261](issues/261.md) | Deliver a requested recurring archive brief privately in ChatGPT Desktop | Migrated |
| [#263](issues/263.md) | Choose how one MCP connection exposes named archive sources | Previously closed |
| [#264](issues/264.md) | Choose how existing archive connections and tracked topics carry forward | Previously closed |
| [#265](issues/265.md) | Choose where the TeleVault MCP endpoint can be reached | Previously closed |
| [#266](issues/266.md) | Choose the API token lifecycle for TeleVault MCP | Migrated |
