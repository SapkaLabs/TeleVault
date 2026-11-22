# Archive data model

Approved for Part 3 at design commit `4038861`. The archive starts empty under [ADR 0011](../adr/0011-fresh-overhaul-archive.md). The [architecture](architecture.md#data-and-consistency) and the [glossary](../../GLOSSARY.md) define ownership and terminology. The [capture](windows-mvp-archive.md), [work and replay](windows-mvp-jobs-events.md), [storage](windows-mvp-storage.md) and [policy](windows-mvp-policy.md) contracts govern state transitions.

## Identity and scope

Use immutable C# value types and register an EF Core value converter for each identifier. `WorkspaceId`, `ApplicationUserId`, `TelegramAccountId`, `TelegramUserId`, `PeerId`, `SourcePeerId`, `MessageId`, `SourceMessageId`, `SourceMediaId`, `SourceStreamId`, `ObservationId`, `MediaRevisionId`, `BlobId`, `CaptureBatchId`, `CaptureReceipt`, `ArchiveJobId`, `JobAttemptId`, `BrowserSequence`, `SecurityAuditId`, `PolicyRevision`, `ControlRevision` and `OwnershipGeneration` are distinct even where they share a 64-bit representation. `ArchiveIdentity`, `MediaObjectKey`, `CaptureDeliveryId`, `RegistrationRevision`, `SessionAttemptId`, `JobOwnerId` and `BrowserStreamEpoch` use opaque string or UUID representations. Reuse existing domain types where they encode the same meaning. Ordered numbers retain their full precision in the database and use strings where the browser contract requires it. A peer's Telegram identity includes both `PeerKind` and `SourcePeerId`. A message's Telegram identity includes its owning peer and `SourceMessageId`.

`W` denotes the workspace and `A` the connected Telegram account in the key descriptions below. Every account archive row has `(W,A)` in its key or a required `(W,A,…)` foreign key. A reference between account archive rows carries both columns even when an independently allocated ID is unique. Projections and account notifications follow the same rule. User, workspace, membership, workspace registration, workspace notification and installation metadata have their corresponding broader scope.

The account operation interface requires a validated account scope. It constructs scoped queries from the operation's scope, and its context rejects missing or invalid workspace/account values before issuing SQL. Workspace operations use explicit workspace-only sets and explicit account grants or account scope where they return account data. Installation startup and offline verification use dedicated entry points. The context and raw sets stay internal to Data. An account selector outside the principal's effective grants is denied at admission. A valid scope with a foreign resource ID yields the same missing result as an unknown ID. A cross-scope write fails the scoped foreign key even when IDs happen to match. FTS matches, counts, snippets and continuation queries join to authorized scoped projection rows before producing results.

## Records

| Record | Key and relationships | Contents and lifecycle |
| --- | --- | --- |
| Archive installation | Singleton with `ArchiveIdentity` | Storage identity, database format and media-store initialization. `store.id` must match database identity. |
| Application user | `ApplicationUserId` | Local application identity. External sign-in bindings are deferred. |
| Workspace | `W` | Archive owner. |
| Workspace membership | `(W, ApplicationUserId)` | Role, allowed operations, active state and authorization revision. Owner, Operator and Reader all observe account grants. |
| Telegram account grant | `(W, ApplicationUserId, A)` | References both the membership and account. Revocation and its audit event commit together. |
| Security audit event | `(W, SecurityAuditId)` | Acting application user, target and optional scoped account, action, outcome, operation revision and time. Append-only. |
| Telegram registration | `W` | Revision pointing to protected registration material held outside the database. |
| Telegram account | `(W,A)` | Connection name and stable verified Telegram identity. Active identity is unique across workspaces. Disconnect retains archive provenance. A different identity cannot take over an existing archive. |
| Telegram session | `(W,A)` | Registration revision, authorization generation, attempt, state and protected session reference. Protected session files remain outside the database. |
| Account control | `(W,A)` | Ownership generation, control revision, capture pause and source admission. The write transaction checks these values against the worker's authority. |
| Peer and chat | `(W,A,PeerId)` | Unique `(W,A,PeerKind,SourcePeerId)`. The SQLite search projection uses a separate stable row ID, so peer IDs can repeat across accounts. Peer directory metadata and chat selection/availability can change. The observed sender metadata on each observation remains fixed. |
| Chat migration | `(W,A,predecessor PeerId)` | Scoped successor when known, proof and observation time. Unique scoped successor for a verified one-to-one link. Both histories keep their original keys. |
| Message | `(W,A,MessageId)` | Required scoped peer and unique `(W,A,PeerId,SourceMessageId)`. Can exist with only a source-deletion observation. |
| Capture batch and input | `(W,A,CaptureBatchId)` and `(W,A,CaptureBatchId,ordinal)` | Delivery and previous/committed receipt, authority, recorded outcome, origin, protected source evidence, optional resolved message/observation and observation time. The receipt and delivery uniqueness make replay idempotent. Evidence lacking peer identity remains unresolved. |
| Message observation | `(W,A,ObservationId)` | Required scoped message and capture input provenance. Source order and source times are optional. Observed time, text, deletion, sender snapshot and original disposition are immutable. Transition replay links to the previous observation. |
| Observation resolution | `(W,A,ObservationId,resolution sequence)` | Append a later resolution and its provenance. Use persisted disposition and resolution order to rebuild current state. Old backfill and incomparable evidence remain available in history. |
| Current conversation | `(W,A,MessageId)` | Winning observation, scoped chat/message order, source time and visible source-deletion state. Rebuildable. |
| Search document and FTS terms | Scoped document keyed by `(W,A,MessageId)` for message text or `(W,A,PeerId)` for chat names | Derived from current conversation and chat catalog. The FTS row points to a unique projection row ID whose owning row carries scope. Counts, snippets and result IDs use the scoped join. |
| Media revision | `(W,A,MediaRevisionId)` | Required scoped observation plus unique attachment position. Immutable Telegram media metadata, including the originally observed source reference. |
| Media acquisition | `(W,A,MediaRevisionId)` | Mutable staged transfer state, refreshed reference verified for the same revision, storage reservations, offsets and availability. Losing access or refreshing a reference leaves the revision intact. |
| Blob and chunk verification | `(W,A,BlobId)` and `(W,A,BlobId,offset)` | Immutable managed storage key and verified length/hash facts for retained bytes. The media acquisition owns any attached blob through a scoped reference. File bytes remain in the media store. |
| Source checkpoint | `(W,A,stream)` | Committed receipt, protected source position and peer evidence, connection state and generation. Advances with the corresponding durable input outcomes. |
| Capture coverage | `(W,A,coverage sequence)` | Optional scoped batch, gap or ambiguity reason, and observed interval. |
| Backfill cursor | `(W,A,PeerId,scan identity)` | Independent recoverable page position and scan bounds, updated with the page outcomes. |
| Capture policy and policy revision | `(W,A)` and `(W,A,PolicyRevision)` | Desired/applied revision heads and append-only revision provenance. Selections at a revision reference scoped chats. Explicit selection and verified inherited selection have separate provenance. The expected revision guards edits. |
| Archive job | `(W,A,ArchiveJobId)` | Unique scoped logical target and operation kind. Targets carry the required scope and immutable scan/media identity. Store current result, eligibility, waits, retries and current attempt. |
| Job attempt | `(W,A,ArchiveJobId,JobAttemptId)` | Owner, generation, control/policy revision, expiry and outcome. A completion, renewal or publication checks the scoped live attempt and current fences. |
| Browser stream and notification | `(W)` and `(W,BrowserSequence)` | Epoch, high-water and retained floor. Notification holds scope, small resource identity, version and committed time. Account events require a scoped account FK. Workspace-only events have their own explicit scope. |
| Reader preferences | `(W,ApplicationUserId)` | Theme/revision and last permitted account/chat. References carry the same workspace/account scope. |

The shared archive operation starts one short unit of work. Batch admission validates generation/control/policy and prior receipt, writes input outcomes, appends observations, updates eligible projections, enqueues required jobs and adds browser notifications before advancing the checkpoint and committing. Media publication validates file results recorded outside the database, then checks attempt/ownership and commits availability, job outcome and notification together. Reader snapshot and replay use one consistent read transaction per bounded response. Filesystem/network work and waits remain outside these transactions.

The offline `--rebuild-projections <workspace> <account>` command derives the account's current conversation and search documents in bounded pages in one write transaction. The provider refreshes its term indexes from the resulting projection rows. Rebuild respects the same dispositions as capture, including deletion markers and historical-only or unresolved evidence. Ordinary capture maintains the same projections in its commit.

## Secondary indexes and constraints

Primary keys and required scoped foreign keys serve identity joins. Add an explicit child-side FK index where the listed operation traverses it and the key order leaves the child lookup uncovered. The following access paths refer to the named Part 2 archive operations and their SQL in the [baseline inventory](../implementation/part3-mvp-sql-inventory.md).

| Indexed key or predicate | Part 2 operation and access path |
| --- | --- |
| Telegram account `(TelegramUserId)` unique where active | `TrySaveTelegramAuthorization` checks identity ownership before activation. |
| Telegram account `(W,normalized name,A)` | `ReadReaderAccounts` orders the workspace account list. |
| Membership `(ApplicationUserId,W)` and grant `(W,ApplicationUserId,A)` | `ReadTelegramSetup` and `ReadReaderAccounts` are the workspace account enumeration paths. Durable Access resolves their account grants through these keys. |
| Peer `(W,A,PeerKind,SourcePeerId)` unique | `TryPublishTelegramDiscovery` resolves source peers, and `CommitLive` identifies the selected chat. |
| Chat selection `(W,A,selected,PeerId)` and catalog `(W,A,PeerId)` | `ReadTelegramLivePlan` finds active targets. `ReadTelegramCatalog` pages scoped discovery by chat ID. |
| Chat migration `(W,A,successor)` unique | `ReadReaderTimeline` and `ReadReaderSnapshot` resolve both directions. |
| Message `(W,A,PeerId,SourceMessageId)` unique | `CommitLive` resolves message identity, and `ReadReaderHistory` resolves its source anchor. |
| Capture batch `(W,A,CaptureDeliveryId)` and `(W,A,CaptureReceipt)` unique for live deliveries | `CommitLive` checks exact delivery replay and the durable receipt. |
| Observation `(W,A,MessageId,ObservationId)` | `ReadReaderHistory` and `ReadRetainedObservation` page retained history under the source anchor. |
| Observation `(W,A,MessageId,source stream,source order)` | `CommitLive` checks comparable transitions and duplicate evidence. |
| Current conversation `(W,A,PeerId,SourceMessageId)` and `(W,A,PeerId,source time)` | `ReadReaderTimeline` and `ReadReaderSnapshot` page messages. `ReadReaderRoster` fetches the latest message and latest source time. |
| Search document `(W,A,PeerId,document ID)` and provider term index | `SearchReader` restricts chat visibility, text-match counts and page hits to the selected account and optional chat. |
| Media revision `(W,A,ObservationId,attachment position)` unique, and media acquisition `(W,A,MediaRevisionId)` | `ReadSharedMedia` pages attachments for the chat and `ReadReaderOriginal` resolves one attachment with its acquisition facts. |
| Coverage `(W,A,reason,coverage sequence)` | `ReadTelegramCaptureHealth` checks whether the account has recorded gaps. |
| Archive job `(W,A,kind,logical target)` unique | `CommitLive`, `TrySetTelegramSelection` and `ScheduleTelegramReconciliation` make job creation idempotent. |
| Archive job `(W,A,status,kind,eligible time,ArchiveJobId)` and `(W,ArchiveJobId)` | `TryClaimTelegramHistory` and `TryClaimMediaTransfer` find eligible work. `ReadArchiveJobs` and `ReadWorkSnapshot` page the workspace queue. |
| One open attempt per scoped job | `TryClaimTelegramHistory` and `TryClaimMediaTransfer` admit one attempt. `RecoverBulkWork` and claims inspect interruptions. |
| Browser notification `(W,committed time,BrowserSequence)` | `MaintainBrowserReplay` and `ReadArchiveReplay` prune and validate retention. The stream sequence key serves replay order. |
| Archive job `(status)` | `TryClaimTelegramHistory` and `TryClaimMediaTransfer` check the installation-wide running-job limit. |
| Blob `(storage key)` unique | `TryClaimMediaTransfer` allocates a unique storage key. `ReadReaderOriginalChunk` validates that key before serving the scoped range. |
| Peer `(SearchId)` unique | `SearchReader` joins matching FTS5 chat names to scoped peer rows. |

EF also indexes foreign keys whose columns are uncovered by the primary or secondary keys above. The generated migration lists these by physical name. The operations below explain the relationships they protect or traverse.

| Indexed references | Operation |
| --- | --- |
| Job by media or peer, acquisition by blob or job | `TryClaimMediaTransfer`, `RecheckMediaStorage`, `ReadArchiveJobs` and `ReadReaderOriginalChunk` resolve a media or peer target and its acquisition. |
| Input replay by original observation, observation by unique batch/ordinal, coverage by batch | `CommitLive` records the exact previously accepted observation, durable intake and any coverage evidence. |
| Selection by peer or inherited peer | `TrySetTelegramSelection` records selection provenance and preserves the scoped peer references. |
| Current conversation by observation, search document by message or observation | `CommitLive` stores projection references. `ReadRetainedObservation` resolves retained content through the search document. |
| Browser notification by account, reader settings by last account/peer | `ReadArchiveReplay` checks account grants. `SaveReaderPreferences` validates that the saved target belongs to the same scope. |
| Security audit by actor membership or account | `CreateTelegramAccount`, `TrySaveTelegramAuthorization` and `TrySaveTelegramRegistration` now retain audit evidence. These audit references have no MVP counterpart. |

## Provider decisions

| SQLite | PostgreSQL |
| --- | --- |
| **Migrations.** This provider owns its EF migrations and snapshot. Inspect application ID and migration history read-only before accepting a supported file. Reject incompatible/newer archives before writer configuration. Migrate supported files under the writer lease with transactional DDL and preserve a recovery path. | **Migrations.** PostgreSQL provider owns separate EF migrations, history and a startup migration lock. Check migration history before enabling application writes. |
| **Full-text search.** FTS5 indexes the scoped relational projections. Parameterized `MATCH` and snippet SQL stay in the SQLite provider. Use the existing tokenization and keyset ordering. Rebuild under the production writer rule. | **Full-text search.** Use scoped `tsvector` projections and GIN with qualified dictionary and snippet behavior. Keep SQL and index maintenance in the provider. |
| **Job claiming and locking.** A file/identity writer lease and serialized immediate transactions fence local writes. Compare account generation and attempt state inside each write. | **Job claiming and locking.** Use a short row-locking claim with `FOR UPDATE SKIP LOCKED` or equivalent. Lock the authority row when checking or changing generation alongside claims and publication. |
| **Concurrency tokens.** Application-managed monotonic revisions, generations and attempt identity; compare in the same transaction. | **Concurrency tokens.** Preserve the application-managed tokens and use transactional predicates independent of PostgreSQL's internal row version. |
| **Upsert.** Prefer scoped EF queries and tracked writes or set-based EF DML in one transaction. Keep any measured batched upsert SQL in the provider. | **Upsert.** Preserve the shared EF operations and use provider-owned `ON CONFLICT` for measured cases. The scoped uniqueness constraints remain authoritative. |
| **Date and time types.** UTC instants use ordered integer epoch values with explicit precision. Source-provided and observed times have separate fields. | **Date and time types.** Use `timestamptz` for relational UTC instants at the supported precision and retain the defined encoding for any opaque source protocol fields. |
| **64-bit identifiers.** Signed SQLite `INTEGER` with converters; scope and relationships match the logical keys. | **64-bit identifiers.** Signed `bigint` with the same typed converters and scope. PostgreSQL identity/sequence mechanics belong to the provider. |
| **JSON columns.** Prefer normalized searchable fields. Use versioned serialization for opaque protocol payloads as needed; SQLite stores the appropriate text or bytes. | **JSON columns.** Use `jsonb` for structured JSON that requires database queries and `bytea` for opaque protocol bytes. Preserve version and null semantics. |
| **Text comparison rules.** Identity uses exact comparison. Define normalized display-sort keys where linguistic display order is needed and use stable ID tie-breakers. FTS tokenization is a separate text search contract. | **Text comparison rules.** Preserve exact identity and normalized sort behavior with compatible deterministic collations. Qualify search across actual providers before enabling PostgreSQL. |
| **Transaction isolation.** Use deferred read snapshots and immediate writes, with WAL, synchronous FULL and foreign-key enforcement. | **Transaction isolation.** Use consistent read snapshots for reader plus cursor. Use appropriate isolation and explicit row locks for transactional archive writes and ownership changes. |
| **Busy retry.** Bound SQLite busy waits, roll back on failure and classify retryable contention. Retry only a complete safe unit of work with the same delivery or attempt identity. | **Busy retry.** Classify serialization failure, deadlock and transient connection errors. Retry the complete unit within a bound, resolving ambiguous commits by durable identity. |

## Deferred records

The [Part 1 capability table](architecture.md#deferred-capabilities) establishes the extension points. Each row adds keys and references of its own. Every existing workspace, account, peer, message, observation, media revision, job and attempt key stays valid.

| Capability | Tables to add when delivered |
| --- | --- |
| Capture rules | `PolicyDefaults`, `CaptureRuleRevisions`, `CaptureRules`, `CapturePolicyDecisions`, `CapturePreviewSamples`, `CaptureReevaluationRequests`, `CaptureReevaluationAttempts` |
| Media policy and derivatives | `MediaPolicyRevisions`, `MediaRules`, `MediaPolicyDecisions`, `TranscodeProfiles`, `Derivatives`, `DerivativeProvenance`, `OriginalRetirementIntents`, `OriginalRetirementAuthorizations` |
| Media-to-text | `Connectors`, `ConnectorSecretReferences`, `EgressPermissions`, `ProcessingBudgets`, `ProcessingReservations`, `ProcessingRequests`, `ProcessingAttemptBindings`, `ProcessingResults`, `Transcripts` |
| MCP server | `McpClients`, `McpClientGrants`, `McpClientGrantRevisions`, `McpAuditLinks` |
| Further application access | `ExternalSignInBindings`, `IdentityLifecycleEvents`, `AuditPolicies`, `AccountTransferRequests` |
| Headless and Docker | `ServiceConfigurations`, `ServiceCredentialReferences`, `WorkerHosts`, `OwnershipLeases` |
| PostgreSQL and remote media | PostgreSQL migration ledger and search projection; `MediaStoreBindings`, `StagedUploadIntents`, `VerifiedRemoteObjects`, `MediaRelocationProgress`, `MediaReconciliationProgress` |
| Export, import and archive verification | `PortableManifests`, `PortableManifestEntries`, `PortableSnapshots`, `PortableIntegrityFacts`, `ImportProgress`, `VerificationProgress`, `VerificationReports`, `ImportProvenanceMappings` |
