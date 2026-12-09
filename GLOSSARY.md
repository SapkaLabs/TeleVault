# TeleVault

The language of Telegram archiving, access, and media processing. These terms distinguish archive ownership from Telegram identities.

## Language

**Workspace**:
An independent owner of an archive, connected Telegram accounts, policies, integrations, and access grants. A workspace is the product's tenant.
_Avoid_: Account when referring to archive ownership.

**Application user**:
A person who signs into TeleVault and receives permissions in one or more workspaces.
_Avoid_: Telegram user when referring to application access.

**Workspace membership**:
An application user's relationship to one workspace, with a role and scoped grants that govern access to it.

**Principal**:
The effective application authority for one workspace, including the acting identity, allowed Telegram accounts and permitted operations.

**Ownership generation**:
The current term of one runtime's authority over a connected Telegram account. Work from an older term cannot change the account archive.

**Telegram account**:
A Telegram identity connected to a workspace to supply accessible chats and messages.
_Avoid_: Tenant, application user.

**Telegram session**:
Persistent authorization permitting TeleVault to act as a particular connected Telegram account.
_Avoid_: Browser session.

**Capture pause**:
Suspension of capture for a connected Telegram account while retaining its authorization and archived content.
_Avoid_: Disconnect when authorization remains active.

**Account disconnection**:
Termination of TeleVault's authorization for a connected Telegram account, separate from deleting its archived content.
_Avoid_: Archive deletion, capture pause.

**Peer**:
A Telegram person, group, or channel identified in its Telegram context.

**Chat**:
A conversation accessible through a connected Telegram account, including private conversations, groups, and channels.

**Sender**:
The Telegram person or channel attributed as the author of a message. A sender is not necessarily an application user or connected account.

**Archive**:
The retained messages, observed changes, media references, and related metadata owned by a workspace. An archive does not imply the ability to restore a conversation into Telegram.

**Message observation**:
A captured message state or source-deletion notice seen through a connected Telegram account, with its observation time and source provenance.

**Account archive**:
The captured history and coverage belonging to one connected Telegram account within a workspace. Another account's observations do not silently fill or replace it, even when both observe the same chat.

**Named data source**

A collection of archived chats that an **Application user** makes available to an assistant under one name. TeleVault maintains the built-in source automatically, and the user can include the same chat in several custom sources.

**Account dashboard**:
The workspace home for monitoring capture and archive work across its Telegram accounts and opening an account's Viewer or Configuration.

**Viewer**:
The browser area for reading one Telegram account's archive and inspecting its chats, messages, captured changes and media.
_Avoid_: Viewer as a name for the Reader role or an application user.

**Group profile link**:
The archived relationship between a Telegram person and the original group where the connected account saw them through a message or membership evidence. A departure leaves the link intact.

**Roster coverage**:
How much of a group's membership the connected account could establish from a roster observation.

**Membership observation**:
Evidence that a Telegram person was present in or departed from a group, with its source and observation time. A **Group profile link** can exist without membership evidence.

**Chat migration**:
A verified source relationship between a predecessor chat and its successor. Their histories remain attributable to their original chats even when presented as a continuous conversation.

**Capture coverage**:
The recorded extent and limitations of what an account archive observed, including known gaps and intervals whose completeness is uncertain.

**Archive job**:
A recorded obligation to perform work for an owned archive target, such as acquiring one media revision. Its identity survives retries and worker restarts.

**Job attempt**:
One claimed execution of an archive job, with its own owner, progress and outcome. Repeating an attempt does not create a new logical archive target.

**Download service**:
The authority for the operational status of media downloads, including queue state, active attempts and progress across its **Download agents**.

**Download agent**:
An executor of acquisition **Job attempts** that reports its activity and outcomes to the **Download service**.

**Media processing worker**:
An executor of **Job attempts** that derive outputs such as transcripts or compressed copies from archived media.

**Archive query service**:
The source of authorized search results and archive metadata for callers such as the **Viewer** and **Account dashboard**.

**Browser notification**:
A delivery record informing an authorized browser that committed archive or work state changed. Its delivery lifetime is separate from retained captured history.

**Captured change history**:
The retained chronology of distinct observed message and media changes, including source deletions. It contains captured observations, not changes that TeleVault never saw.

**Media revision**:
The media associated with a particular observed version of a message, together with its retained bytes or recorded availability. Replacing media in Telegram does not replace an earlier archived revision.

**Source deletion**:
A removal observed in Telegram and recorded in captured change history, separate from deleting retained archive content.
_Avoid_: Archive deletion when only the Telegram source changed.

**Capture policy**:
Rules determining which accessible chats and messages enter the archive.

**Media policy**:
Rules determining which discovered media are downloaded, transformed, retained, or sent to a processor.

**Policy decision**:
The recorded result and explanation of evaluating an item against a particular policy revision.

**Original**:
The media bytes obtained from Telegram, before TeleVault transforms them. Telegram may already have compressed the uploaded file.

**Download service**:
The module that reconciles durable media work and publishes account-scoped download status from archive commits and agent reports.

**Download agent**:
An executor that transfers or verifies an original and reports against its assigned attempt. The desktop controls original publication and Telegram session custody.

**Archive query service**:
The module that serves scoped Viewer metadata and search through short read snapshots and caches current chat metadata.

**Media worker**:
An independently scheduled executor that processes an archived original and reports against its assigned attempt. Its result can become a derivative once the archive accepts it.

**Derivative**:
A rendition or extracted result produced from archived media, such as a compact video, thumbnail, or transcript.

**Blob**:
A stored object containing file bytes. Ownership and permission to read a blob come from archive references, not possession of its identifier.

**Backfill**:
The acquisition of accessible historical messages and media preceding the live archive position.

**Reconciliation**:
A later check of accessible Telegram state against recorded archive state to identify missed or changed information.

**Connector**:
An integration with a content-processing provider, such as a transcription or OCR engine, using explicitly configured credentials and data-transfer permissions.


**Archive worker**:
The running part of TeleVault that captures selected chats, maintains the archive and serves its reader and administration. Stopping it takes those capabilities offline while preserving the archive.

**Diagnostic session**:
The identity of one application launch in diagnostic records. One desktop diagnostic session can contain several archive worker runs.
