# Metadata and blob durability: bounded evidence report

Retrieved and inspected: **2026-11-12**. Research ticket: [Research metadata and blob durability guarantees](https://github.com/SapkaLabs/TeleVault/issues/5), under [TeleVault: route to an implementation-ready specification](https://github.com/SapkaLabs/TeleVault/issues/1).

Starting context is revision `1fb1ec985a6abb70a26e4f7efeb9136deafb8260`: [baseline](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md), [glossary](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/GLOSSARY.md), and [architecture candidates](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/architecture.md). Their local counterparts are [baseline](../specs/baseline.md), [glossary](../../GLOSSARY.md), and [architecture](../specs/architecture.md). U requirements remain constraints; D requirements and E additions retain their proposed status. This report supplies evidence for D06/D09/D11; it selects no database, library, provider, supported platform, threat model, or recovery target.

## Answer and evidence boundary

SQLite and PostgreSQL provide database transactions, not a transaction joining SQL, a blob backend, and browser delivery. `object_store` exposes object-oriented atomic publication and conditional operations, with important implementation exceptions. OpenDAL exposes a wider capability-based interface whose filesystem behavior depends on configuration. Neither library supplies TeleVault's archive references, workspace authorization, stale-worker fencing, relocation protocol, or safe garbage collection. The concrete evidence below supports keeping those responsibilities explicit rather than inferring them from a storage abstraction.

**No storage service, database, application, benchmark, crash test, real Telegram login, or external Telegram-Archive installation was run or modified.** All guarantees below are documentation contracts or source observations. Sections marked **Inference/proposal** describe obligations and candidate protocols to validate later. Existing upstream tests were read only as repository context, not executed as TeleVault tests. No upstream code was copied or adapted; the [notices](../../THIRD_PARTY_NOTICES.md) and [seven-file reference manifest](../../third_party/telegram-archive/manifest.json) remain unchanged.

## Inspected versions and source policy

| Component | Inspected pin and primary evidence | Limits |
|---|---|---|
| `object_store` | Release **v0.14.2**, commit [`279572ea60f3a7a6e5237e066a6f4a35eee611e0`](https://github.com/apache/arrow-rs-object-store/commit/279572ea60f3a7a6e5237e066a6f4a35eee611e0); [release record](https://github.com/apache/arrow-rs-object-store/releases/tag/v0.14.2). Interface, local, AWS, multipart and upload source inspected. | Release API returned publication date 2026-09-15. Source analysis is not certification of any filesystem or S3 endpoint. |
| Apache OpenDAL | Release **v0.59.5**, commit [`fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e`](https://github.com/apache/opendal/commit/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e); [release record](https://github.com/apache/opendal/releases/tag/v0.59.5). Core, FS/S3 service and retry-layer source inspected. | Release API returned publication date 2026-10-18. This modular release uses `opendal-core` and separate service/layer crates; the earlier alternatives report's default-branch pin is a different revision. |
| SQLite | **3.54.1**, [release history](https://sqlite.org/changes.html), source ID `555e07ef33f69a0957d24d8e555b702464a131d6f1607f4c3c1e4551e8e6ca76` (2026-10-16); [Git mirror version pin](https://github.com/sqlite/sqlite/commit/57520227c95396ce39ba6ecaac8d475b78dd3964). | SQLite conceptual documentation URLs are moving pages, retrieved on the date above; a source version pin does not freeze their text. No bundled Rust SQLite build, VFS, compile options, or runtime settings were examined. |
| PostgreSQL | **18.6**, tag `REL_18_6`, commit [`724edf9bde9d356724ad384a2e196edc3c9f80f7`](https://github.com/postgres/postgres/commit/724edf9bde9d356724ad384a2e196edc3c9f80f7); [18 release notes](https://www.postgresql.org/docs/18/release.html). Pinned [NOTIFY SGML][pg-notify-pin], [WAL SGML][pg-wal-pin], and [MVCC SGML][pg-mvcc-pin] cross-checked. | Other citations use the major-version `/18/` manual as retrieved, not `/current/`. No server settings, failover topology, or backup were tested; no claim about a different major version. |
| Amazon S3 | Current official general-purpose-bucket consistency, checksum, conditional-write, multipart and GetObject documentation; **S3 REST API 2006-03-01**, retrieved 2026-11-12. | AWS publishes moving service documentation, not an immutable service binary/version for this review. No immutable documentation revision was available from the cited pages. Claims do not transfer to every “S3-compatible” service or to directory buckets/S3 Express. |
| Cloudflare R2 | First-party consistency documentation at commit [`cd05cefb3c3e3c9cdb43f3e2513650f0375331ff`][r2-consistency] (path's latest commit observed, 2026-11-10). | A contrasting backend contract only, not a provider recommendation or an inspected deployed server version. |
| Encryption example | Google's [Tink Streaming AEAD documentation][tink], page last updated 2025-03-25, retrieved 2026-11-12. | Establishes that authenticated segmented reading is possible; does not establish Rust bindings, packaging suitability, or a chosen TeleVault format. |

Authenticated `gh` verified the research ticket was open, assigned to `bondarenkod`, and labeled only `wayfinder:research` before investigation. The requested remote research branch was absent before report creation. Versioned docs.rs pages for the inspected library versions were unavailable through the browsing tool; immutable upstream raw sources were accessible and used instead. No missing source prevents answering the bounded question, but unspecified endpoints, hosts, encryption choices and durability settings remain unverified.

## Blob libraries: interface versus implementation

### Publication, conditions, and local durability

| Candidate | Documented/source-observed behavior at the pin | Gap relevant to TeleVault |
|---|---|---|
| `object_store` interface | `put_opts` promises whole-object visibility. `PutMode` distinguishes overwrite, create-only and version-conditional update; `UpdateVersion` carries ETag and version. Default rename is copy followed by deletion, with no guarantee that source deletion is simultaneous or checks the copied generation. Generic multipart options have no `PutMode` field. [Interface][os-api] | Atomic object publication is not atomic rename of two keys, SQL commit, or generic multipart compare-and-swap. Preserve backend errors rather than silently replacing conditions with a read-then-write check. |
| `object_store` local FS | Publishes staged files by rename or create-only hard link. Update mode is unimplemented; copy uses hard links and cannot cross filesystems. `with_fsync(true)` syncs written files and affected directories on Unix; it is disabled by default. Directory sync is a no-op outside Unix. Standalone deletes are not covered by that option. ETags derive from inode/size/mtime, not a byte digest. [Local source][os-local] | Atomic visibility and power-loss durability are separate. No Windows-equivalent directory durability follows from this implementation. Hard-link copies share file identity, so external in-place mutation is outside a safe immutable-object discipline. |
| OpenDAL interface | `Capability` reports available operations, conditional variants, metadata and limits, including capabilities supplied by layers. `Operator` exposes range reads, copying, renaming and listing; capability availability does not assert a common backend consistency or crash-durability model. [Capabilities][od-cap], [Operator][od-operator] | Inspect capabilities and selected backend/configuration. A configured operator or successful builder is not evidence that a remote endpoint implements every advertised condition. |
| OpenDAL local FS | `atomic_write_dir` is optional. Without it, writes target the destination directly; with it, normal writes use a temporary file and rename at close. Existing-file append uses in-place writing. Close flushes/syncs the file, then renames; this close path contains no parent-directory sync. Abort removes a staged file but is unsupported without staging. [FS writer][od-fs-writer] | Require an explicit staging policy for complete-object visibility, same-filesystem placement, and host-specific durability evidence. A successful close alone does not prove the renamed directory entry survives power loss. |
| OpenDAL local conditions and roots | Builder advertises `write_with_if_not_exists` and creates a missing root. Direct writing uses `create_new`; staged writing first checks destination existence, then later renames a temporary file. [FS builder][od-fs], [FS core][od-fs-core], [FS writer][od-fs-writer] | **Source inference, untested:** two staged writers can both pass the absence check, then replace the destination on a filesystem allowing replacement rename. Do not treat that staged combination as proven create-once publication. A missing mount can also look like an ordinary directory and be recreated. |
| Library S3 adapters | `object_store` supports conditional PUT via configured ETag matching and has backend-specific create-only-copy strategies. OpenDAL S3 advertises conditional read/write variants but returns Unsupported for rename; its configured upload checksum choices here are CRC32C or MD5. [AWS conditions][os-conditions], [AWS implementation][os-aws], [OpenDAL S3][od-s3] | Capabilities and supported checksum algorithms differ from the full backend API. Copy/delete is a workflow with an intermediate two-object state, not a portable atomic move. |

**Inference/proposal:** immutable, attempt-specific storage keys plus an authoritative database pointer avoid relying on a common replace-in-place or rename contract. A worker can upload under its own attempt, verify bytes, then compete to publish the SQL reference. Losing attempts become cleanup candidates. This is an alternative to conditional final-key publication, not a product decision; both still need crash recovery and fencing. A hash-shaped key provides neither workspace authorization nor proof of stored-byte integrity.

### Range reads, multipart retry, and integrity

`object_store` multipart completion publishes the assembled object after all part futures finish. Explicit abort is available; dropping an upload cannot clean remote S3/GCS parts, and process death can prevent abort altogether. Its lower-level `MultipartStore` exposes upload ID, part IDs, completion and abort, but is not the universally implemented interface. This permits an application to retain resumable state for supported backends; it does not persist that state automatically. [Upload contract][os-upload], [low-level API][os-multipart]

OpenDAL writers require close or abort. Its S3 writer maps multipart initiation, part upload, completion and abort to requests; it does not by itself make a job resumable after process loss. `RetryLayer` retries temporary failures and documents cancellation/layer-order sensitivity for stateful bodies. In-process retries are therefore distinct from a durable job retry, and from resuming a specific upload after restart. [Writer contract][od-writer], [S3 writer][od-s3-writer], [retry layer][od-retry]

Amazon S3 documents independent part retransmission, reuse of a part number replacing that part, and an upload ID plus part/ETag records for completion. Incomplete uploads persist until completed/aborted or lifecycle cleanup; concurrent part requests may still finish around abort. Completion timeout is an ambiguous outcome requiring reconciliation, not proof that no object exists. A completion response may contain an error within HTTP 200, so response parsing matters. [Multipart lifecycle][s3-multipart], [completion API][s3-complete]

Both Rust interfaces expose byte-range retrieval. AWS GetObject supports one range per request and conditional/versioned reads; multiple ranges require multiple requests or library coalescing. For mutable keys, separate range requests can otherwise observe different versions. **Inference/proposal:** pin an immutable key/version for a media response, apply authorization before every read, validate range bounds, and avoid claiming a full-object integrity check from a partial read. [Object API][os-api], [OpenDAL Operator][od-operator], [GetObject][s3-get]

ETags must be stored as opaque backend validators. AWS documents that multipart ETags are not necessarily the whole-file MD5; server-side encryption and upload method also affect interpretation. Explicit checksum APIs distinguish full-object and composite checksums and algorithm support. A CRC is useful for accidental corruption detection but does not authenticate a malicious replacement. **Inference/proposal:** record algorithm, digest, byte length and whether they describe plaintext or ciphertext; verify relocation by reading/checking the destination bytes or a specifically trusted equivalent. An ETag match or successful HEAD alone is insufficient. [S3 checksum semantics][s3-checksum]

### Concrete backend guarantees do not follow from “S3-compatible”

| Operation/property | Amazon S3 general-purpose buckets | Cloudflare R2 / unspecified endpoints |
|---|---|---|
| Read/list after write/delete | AWS documents strong object read-after-write consistency, atomic updates to a single key, and visibility of completed changes in subsequent listings. It does not provide atomic updates across keys. [Consistency][s3-consistency] | R2 separately documents strongly consistent read, metadata, delete and list operations. Its IAM permission changes are eventually consistent, and cache paths can differ from direct storage access. [Pinned R2 contract][r2-consistency] |
| Conditional publication | AWS documents `If-None-Match` and `If-Match` for supported writes, including multipart completion. Failure status and concurrent-delete races need operation-specific handling; a multipart 409 can require a new upload. [Conditional writes][s3-conditions] | R2 explicitly documents atomic evaluation of conditional PUT at commit. This is a provider statement, not a consequence of an S3 client interface. No MinIO, Ceph, NAS gateway, or other unspecified endpoint/version was validated. |
| Rename/staging | The inspected adapters provide either unsupported rename or copy/delete. Upload directly to a unique key and publish a reference, or copy from staging with an explicit recovery plan. | An endpoint may expose additional rename APIs, but neither a generic interface name nor this report establishes their availability, atomicity or crash durability. |
| Listing and absence | Strong listing does not make a paginated scan plus simultaneous SQL reads one cross-system snapshot. GetObject may return 403 rather than 404 for an absent object when list permission is missing. [GetObject][s3-get] | An empty list or NotFound-like error from a misconfigured endpoint/root cannot safely establish mass deletion. Permissions, credentials, region/root/bucket identity and health need separate diagnosis. |

The last two rows' workflow conclusions are **inferences** from the cited operation scopes. No endpoint-specific retention, replication, availability, durability SLA, cache policy, versioning or object-lock configuration has been selected or verified. Versioning can also leave old versions after a logical delete; cleanup must distinguish logical retirement from physical reclamation rather than promising that deleting one key erases all copies.

Local filesystem enumeration is also a traversal, not a transactionally frozen archive inventory. OpenDAL's FS lister explicitly tolerates a directory disappearing during iteration and skips entries deleted between directory enumeration and metadata retrieval. **Inference:** even successful traversal cannot justify treating the result as a stable SQL/blob snapshot or deletion authority under concurrent changes. [FS lister][od-fs-list]

## Metadata guarantees and deployment restrictions

| Concern | SQLite at the inspected baseline | PostgreSQL at the inspected baseline |
|---|---|---|
| Transactions and writers | Multiple readers, one simultaneous writer. `BEGIN IMMEDIATE` obtains the write transaction early and can fail with BUSY. Deferred read-to-write upgrade can also fail. This is not a multi-host distributed-writer database. [Transactions][sqlite-tx] | MVCC supports concurrent transactions. Default Read Committed does not make a multi-statement read/check/write invariant serializable; higher isolation can require whole-transaction retries. [Isolation][pg-isolation], [pinned MVCC][pg-mvcc-pin] |
| Commit durability | WAL with synchronous FULL adds a WAL sync per commit; NORMAL can lose acknowledged transactions after OS crash/power loss while retaining consistency. Rollback-journal durability has different FULL/EXTRA caveats. Storage must honor syncing. [Synchronous][sqlite-sync] | Durability depends on `fsync`, WAL settings and actual storage. Disabling synchronous commit permits recent acknowledged-transaction loss; disabling fsync risks corruption. Replication/failover durability requires an explicit topology and acknowledgement policy. [WAL settings][pg-wal-settings], [reliability][pg-wal-pin] |
| Database checkpoint | Moves WAL content into the database. Long readers can prevent completion and grow WAL; checkpoint scheduling and temporary capacity matter. This is distinct from a Telegram source checkpoint. [WAL][sqlite-wal] | Database WAL/checkpoints support recovery; they do not establish a TeleVault event cursor or a blob commit boundary. A base backup plus retained WAL supports PITR, with its own administration burden. [WAL][pg-wal-pin], [PITR][pg-pitr] |
| Filesystem / locking | WAL requires same-host participants and shared memory; it does not work over a network filesystem. Broken filesystem locks, renaming/unlinking an open database, or mismatching database and journal files can corrupt it. [WAL][sqlite-wal], [corruption cases][sqlite-corrupt] | Clients can run on separate hosts, but the database server owns its storage and locks. A shared database does not make the workers' local blob directories shared. File-system and power-loss assumptions still apply. [Reliability][pg-reliability] |
| Backup | Online Backup API or VACUUM INTO creates a database copy. Arbitrary copying of a live main file is unsafe; WAL is persistent state and must not be separated/deleted casually. A database snapshot does not include external blobs/keys. [Backup][sqlite-backup], [WAL][sqlite-wal] | `pg_dump` takes a consistent database view; physical backup/PITR uses base backup and WAL. Neither includes independent object storage or separately managed keys. [Dump][pg-dump], [PITR][pg-pitr] |

**Inference/proposal:** native-local SQLite is credible within a chosen same-host filesystem envelope; PostgreSQL is a candidate for independently deployed workers. Alternatives remain SQLite or PostgreSQL for both modes (different packaging/operational tradeoffs), or the proposed dual-backend split. The documents contain no workload, supported-host matrix or measurements with which to choose. Docker volumes do not, by themselves, prove correct filesystem locks, persistence, power-loss durability or backup.

For A09, budget metadata WAL/journal, staging, downloads, derivatives, verification, indexes and backup alongside final blobs. A free-space check is only an observation and races with other writers; TeleVault needs admission/reservation policy and handling of disk-full errors without publishing success. A pool of database connections does not remove SQLite's single-writer limit. Short transactions and bounded retries must not hold SQL locks throughout network upload or transcoding. These are proposed operational obligations, not measured capacity requirements.

## SQL, checkpoints, outbox, and stale workers

### Transaction and delivery patterns

**Inference/proposal, following the architecture candidate:** atomically commit normalized archive changes, their source checkpoint, required job intents, and an outbox/committed-event row in the same metadata database. Use stable logical identities plus uniqueness constraints for replay. Advance a source checkpoint only for the durable observations it represents; pending media may remain explicit jobs rather than falsely complete media. SQL transaction rollback cannot undo an already completed external upload or provider request.

An outbox dispatcher reads committed intents, delivers at least once, and records progress. A crash after delivery and before acknowledgement causes duplicates; consumers must deduplicate. Each browser or serving core needs its own authorized replay position or explicit snapshot resynchronization. “One worker claimed the outbox item” must not mean only one browser/core receives the archive change. Define retention, bounded buffering and snapshot/stream handoff separately. These are application guarantees needed for R10/R17 and A05, not built-in exactly-once semantics.

PostgreSQL NOTIFY is delivered after commit, only to listening sessions, can fold duplicate payloads within a transaction, and can be delayed by a listener's transaction. Its shared queue can fill and cause notifying transactions to fail at commit. Notifications are visible to database users, so they must not carry private archive content. LISTEN registrations end with the session; startup has a documented race requiring LISTEN commit followed by state inspection. **Inference:** use notification only as a wake-up hint; persistent rows and reconnect scanning provide durability. [NOTIFY][pg-notify-pin], [LISTEN][pg-listen]

**Cursor hazard:** PostgreSQL sequence allocation is concurrent and not rolled back. **Inference:** transaction T1 can allocate event 41 and stall while T2 commits event 42. A consumer saving 42 and thereafter fetching only `id > 42` loses T1 when it later commits. Sequence gaps alone cannot distinguish an aborted transaction from a late commit. Candidate solutions include a serialized per-workspace counter updated transactionally under a row lock, a separately ordered committed-event publication stage, or another proven replay protocol. Decide and test one; an auto-increment key alone is not commit order. [Sequence semantics][pg-sequences]

### Leases and fencing

PostgreSQL row locks protect rows until transaction end; advisory locks have session/transaction lifetimes and cooperative semantics. `FOR UPDATE SKIP LOCKED` can distribute queue claims, but deliberately gives an inconsistent view unsuitable as a general completeness query. SQLite's write transaction can serialize a bounded claim/update. These are primitives, not durable ownership generations. [Locks][pg-locks], [SKIP LOCKED][pg-select], [SQLite transactions][sqlite-tx]

**Inference/proposal for A13:** the authoritative lease records owner, expiry and a monotonically increasing generation. Acquisition/renewal/expiry and every result mutation need an atomic generation/ownership predicate in the same transaction as the protected write. A separate “lease is valid” read followed by an unguarded commit is unsafe. Define a lock/update order so takeover and old-worker completion serialize; merely comparing a cached expiry timestamp does not fence anything. Expiry uses an agreed authoritative clock, not competing worker wall clocks.

Database fencing protects only operations that pass through that guard. It cannot retract an old worker's already issued S3 overwrite/delete. Immutable attempt keys and generation-checked reference publication can isolate late uploads; destructive GC and mutable-pointer writes need their own guarded ownership and backend preconditions. A storage ETag is an object validator, not a TeleVault account-lease generation. On restore/failover, ensure old workers cannot continue against newly restored state with reusable generations or credentials. No complete fencing protocol is implemented or proven here.

## Relocation, missing mounts, garbage collection, and recovery

The baseline's disconnected-mount rule is a requirement; neither Rust abstraction recognizes TeleVault's intended disk or archive. `object_store`'s prefixed constructor requires an existing path, whereas OpenDAL's FS builder creates a missing root. Neither proves that an existing directory is the expected mounted volume. [Local constructor][os-local], [FS builder][od-fs]

**Inference/proposal:** maintain backend identity/root generation and a synthetic archive sentinel; check identity, accessibility and operation permissions before writes, reconciliation or deletion. A sentinel alone is not a complete mount detector (it can be copied or exist on the wrong underlying disk); evaluate OS mount/volume identity for selected platforms. Treat inaccessible roots, permission failures, transient service failures, missing keys, corrupt bytes and deliberate retirement as different states. Stop destructive reconciliation on backend identity/health failure. Do not recreate archive content silently on an underlying root filesystem after a mount disappears.

A candidate A10 protocol is resumable copy → destination-byte verification → generation-checked metadata cutover → delayed retirement. Keep stable logical blob identity separate from physical backend/key/version; record copy progress and checksums. Either freeze affected writes or explicitly account for concurrent new references/uploads. Retain old locations while readers/jobs/exports/backups may still use them; retries must recover after any step. A library rename cannot implement a cross-filesystem or cross-provider move, and a successful copy does not choose when the source may be retired.

Candidate GC separates abandoned multipart uploads, unpublished complete attempts, and intentionally retired referenced objects. It must trace references from messages/revisions, originals/derivatives, active jobs, exports, relocation and retained backups; listing is a source of candidates, not the authority to delete. Use a grace period plus a transactionally guarded final eligibility check/tombstone so a concurrent new reference cannot race a stale unreferenced scan. Define how credentials/storage operations prevent late deletion after eligibility changes. Backend health failure pauses GC; a backend lifecycle expiry rule cannot infer SQL liveness. This is a protocol proposal requiring experiments, not an accepted retention policy.

For A14, select a recoverable metadata snapshot and retain every immutable blob version it references plus the corresponding protected keys, schema/format versions and verification manifest. PostgreSQL PITR can restore older references, so deleting blobs used by retained recovery points breaks restore even if current SQL has no references. SQLite's backup API solves database-copy consistency, not this cross-system retention problem. Restores must fence old workers and verify both representative reads and complete manifest coverage before claiming recovery. Replication is not an independently verified backup. [SQLite backup][sqlite-backup], [PostgreSQL dump][pg-dump], [PITR][pg-pitr]

## Metadata/search portability and migration burden

SQLite normally uses dynamic type affinity (STRICT tables are an option); Boolean/time representations differ from a PostgreSQL schema. Foreign-key enforcement must be explicitly enabled/verified on SQLite connections. Both engines have JSON facilities, but SQLite JSONB is not PostgreSQL JSONB and is not a portable interchange encoding. **Inference:** specify canonical IDs, timestamp units/time zones, nullability, text normalization and JSON interchange independently of a toolkit; enforce workspace ownership in keys/constraints and every query. [SQLite types][sqlite-types], [foreign keys][sqlite-fk], [SQLite JSON][sqlite-json], [PostgreSQL JSON][pg-json]

SQLite FTS5 supplies its own virtual tables, tokenizers, MATCH syntax and ranking; external-content indexes require deliberate synchronization/rebuild handling. PostgreSQL uses `tsvector`/`tsquery`, dictionaries/configurations and different ranking/query functions. Equivalent storage interfaces do not imply equivalent stemming, Unicode matching, ordering, snippets or query grammar. **Inference/proposal:** choose a common product-level search contract and permit documented implementation differences, or choose a shared external/indexing engine with its own deployment and consistency burden. Neither alternative is selected. Tenant filtering must precede result/snippet disclosure and protect index/rebuild/backup paths. [FTS5][sqlite-fts], [PostgreSQL search controls][pg-search]

Migrations need separate SQL and failure handling even if Rust repository interfaces are shared. SQLite supports rename/add/drop operations and, since 3.53.0, changing NOT NULL with ALTER COLUMN; many other changes still require table reconstruction with dependencies restored. Avoid the outdated blanket claim that all SQLite ALTER COLUMN operations are absent. PostgreSQL concurrent index creation avoids blocking writes but has transaction restrictions and can leave an invalid index after failure. [SQLite schema changes][sqlite-alter], [PostgreSQL CREATE INDEX][pg-index]

**Inference/proposal:** a dual-backend release must own two migration histories, transactional-invariant tests, data conversion/export mapping, FTS rebuilding, migration locks/version checks, disk-space budgeting, interrupted-upgrade recovery and a defined downgrade policy. A single PostgreSQL backend reduces SQL divergence but adds local service lifecycle/backup packaging; a single SQLite backend narrows safe distributed-writer deployments; the proposed split trades native simplicity for that maintenance burden. No SQLx or ORM automatically proves equivalence. An engine-native dump is not a cross-engine TeleVault export format.

## Encryption and range-read limits without a threat-model choice

Transparent volume encryption and backend-managed encryption can preserve the backend's normal range interface, but expose different plaintext boundaries than application-side blob encryption. GetObject documents server-side-encryption request/key permissions and range behavior; it does not make the application host unable to read plaintext. [GetObject][s3-get]

Tink documents authenticated segments tied to position, with partial decryption possible without processing the whole ciphertext. This shows a route to authenticated seeking; it is not a recommendation to invent a segmented cipher or to adopt Tink in Rust. [Streaming AEAD][tink]

**Inference/proposal:** a whole-object authentication tag cannot generally authenticate an arbitrary isolated ciphertext slice. An established segmented format needs enough complete ciphertext segments, tags and header/key information to authenticate the requested plaintext interval before release. Plaintext offsets differ from ciphertext offsets; reads may expand and buffer. Bind workspace/blob/version context, nonce/segment rules, plaintext length and truncation handling; verify malformed headers, boundaries, reordered segments and key rotation. A verified slice does not prove integrity of unread segments or freshness of an entire older but valid object. Recovery must retain the exact key/format versions. These are questions for D05/D06/D11, not a selected threat model or algorithm. Search indexes, processing temporary files, object sizes and access patterns need their own confidentiality analysis.

## Requirement and scenario coverage

Links resolve to the starting revision; the scenarios are proposed observable evidence, not tests passed by this report.

| Scope | Evidence implication / later observable check |
|---|---|
| [R02/R03/R04](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md#requirement-provenance) (U) | Specify native host/filesystem and server endpoint/version envelopes; compare SQLite/PostgreSQL packaging and FS/S3 adapter capabilities. |
| [R05](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md#requirement-provenance) (U) | SQL/blob/search/GC/backup permissions stay workspace-scoped; no hash/key grants access. |
| [R10; A05](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md#acceptance-scenarios-for-the-first-complete-vertical-slice) (U requirement) | Durable event rows, safe cursor ordering and reconnect replay/resync; notifications are hints. |
| [R15; A09/A10](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md#acceptance-scenarios-for-the-first-complete-vertical-slice) (U requirement) | Reserve work space, preserve all-media policy, distinguish missing mount, verify relocation before cutover/retirement. |
| [R17; A06/A13](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md#acceptance-scenarios-for-the-first-complete-vertical-slice) (D requirement) | Crash boundaries, orphan recovery, idempotent SQL changes, generation fencing and late-upload isolation remain application work. |
| [R19/R21; A14](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/baseline.md#acceptance-scenarios-for-the-first-complete-vertical-slice) (D/E requirements) | Decide key protection/recovery, consistent metadata/blob/key manifests, portable schema/export and verified restoration. |
| [D06/D09/D11](https://github.com/SapkaLabs/TeleVault/blob/1fb1ec985a6abb70a26e4f7efeb9136deafb8260/docs/specs/architecture.md#decisions-for-wayfinder) | This report narrows guarantees and gaps; it closes no downstream selection or human preference. |

## Precise remaining decisions and experiments

1. **D06, human decision:** which native OS/filesystem combinations and concrete S3-compatible product/version/API surfaces must be supported, and what acknowledged-write loss is acceptable after process death, OS crash and power loss? D01/D05 supply constraints; this report cannot infer them.
2. **D06, bounded experiment:** on those hosts, verify staged publication, directory durability, create-only races, range/version behavior, disk-full and mount disappearance. Specifically race OpenDAL FS `atomic_write_dir` plus `if_not_exists`; compare with direct create-new and `object_store` create mode. Source suspicion is not a reproduced defect.
3. **D06/D09, bounded experiment:** kill a synthetic uploader before/after completion and around SQL reference commit; lose the completion response; restart and prove either resumable upload identity or explicit restart/abort plus orphan cleanup. Verify provider-specific conditional multipart completion rather than assuming generic options support it.
4. **D09, decision then experiment:** choose event cursor ordering, retention/resync, lease clock/generation and transaction guards. Delay an earlier sequence transaction, disconnect LISTEN/browser, and release an old owner after takeover; prove no missed committed event or accepted stale result.
5. **D06/D11, decision then experiment:** choose relocation concurrency and GC/backups retention boundaries. Race reference creation with deletion, interrupt every cutover step, restore an older metadata recovery point, and confirm its blobs remain available.
6. **D05/D11, human decision:** which plaintext boundaries and key-loss/recovery outcomes are acceptable? Then evaluate an established encrypted format with authenticated seeking and representative synthetic media; no cipher, key hierarchy or threat model is selected here.
7. **D06/D11, decision then experiment:** choose common search/export semantics and whether two database implementations justify two migration paths. Exercise interrupted upgrades and SQLite-to-PostgreSQL logical interchange with synthetic workspaces rather than engine-specific dump portability assumptions.

No new tickets were published by this worker. The parent owns serialized map-index updates and any follow-on decision tickets.

## Documentation validation

Validation on 2026-11-12 passed: 13 Markdown documents checked for relative links/anchors and reference definitions (30 relative links/anchors); all 51 checked public documentation/source URLs returned HTTP 200; private baseline/tracker context and release pins were separately verified through local Git/authenticated `gh`. All seven manifest entries matched both SHA-256 and byte length. Whitespace validation passed. These checks establish document/reference integrity and source availability, not storage runtime behavior. No application tests exist in this checkout.

## Primary source references

All references were retrieved 2026-11-12. GitHub source links below are immutable commits. SQLite and PostgreSQL rendered manuals and AWS/Google service pages have the mutability limits stated above.

[os-api]: https://github.com/apache/arrow-rs-object-store/blob/279572ea60f3a7a6e5237e066a6f4a35eee611e0/src/lib.rs
[os-local]: https://github.com/apache/arrow-rs-object-store/blob/279572ea60f3a7a6e5237e066a6f4a35eee611e0/src/local.rs
[os-upload]: https://github.com/apache/arrow-rs-object-store/blob/279572ea60f3a7a6e5237e066a6f4a35eee611e0/src/upload.rs
[os-multipart]: https://github.com/apache/arrow-rs-object-store/blob/279572ea60f3a7a6e5237e066a6f4a35eee611e0/src/multipart.rs
[os-conditions]: https://github.com/apache/arrow-rs-object-store/blob/279572ea60f3a7a6e5237e066a6f4a35eee611e0/src/aws/precondition.rs
[os-aws]: https://github.com/apache/arrow-rs-object-store/blob/279572ea60f3a7a6e5237e066a6f4a35eee611e0/src/aws/mod.rs
[od-cap]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/core/src/types/capability.rs
[od-operator]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/core/src/types/operator/operator.rs
[od-writer]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/core/src/types/write/writer.rs
[od-fs]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/services/fs/src/backend.rs
[od-fs-core]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/services/fs/src/core.rs
[od-fs-writer]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/services/fs/src/writer.rs
[od-fs-list]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/services/fs/src/lister.rs
[od-s3]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/services/s3/src/backend.rs
[od-s3-writer]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/services/s3/src/writer.rs
[od-retry]: https://github.com/apache/opendal/blob/fce9cdefdea7c8e54dfbaf3c88c3b6d5ec68146e/core/layers/retry/src/lib.rs
[s3-consistency]: https://docs.aws.amazon.com/AmazonS3/latest/userguide/Welcome.html#ConsistencyModel
[s3-multipart]: https://docs.aws.amazon.com/AmazonS3/latest/userguide/mpuoverview.html
[s3-complete]: https://docs.aws.amazon.com/AmazonS3/latest/API/API_CompleteMultipartUpload.html
[s3-conditions]: https://docs.aws.amazon.com/AmazonS3/latest/userguide/conditional-writes.html
[s3-get]: https://docs.aws.amazon.com/AmazonS3/latest/API/API_GetObject.html
[s3-checksum]: https://docs.aws.amazon.com/AmazonS3/latest/userguide/checking-object-integrity-upload.html
[r2-consistency]: https://github.com/cloudflare/cloudflare-docs/blob/cd05cefb3c3e3c9cdb43f3e2513650f0375331ff/src/content/docs/r2/reference/consistency.mdx
[sqlite-tx]: https://sqlite.org/lang_transaction.html
[sqlite-sync]: https://sqlite.org/pragma.html#pragma_synchronous
[sqlite-wal]: https://sqlite.org/wal.html
[sqlite-corrupt]: https://sqlite.org/howtocorrupt.html
[sqlite-backup]: https://sqlite.org/backup.html
[sqlite-types]: https://sqlite.org/datatype3.html
[sqlite-fk]: https://sqlite.org/foreignkeys.html
[sqlite-json]: https://sqlite.org/json1.html
[sqlite-fts]: https://sqlite.org/fts5.html
[sqlite-alter]: https://sqlite.org/lang_altertable.html
[pg-notify-pin]: https://github.com/postgres/postgres/blob/724edf9bde9d356724ad384a2e196edc3c9f80f7/doc/src/sgml/ref/notify.sgml
[pg-wal-pin]: https://github.com/postgres/postgres/blob/724edf9bde9d356724ad384a2e196edc3c9f80f7/doc/src/sgml/wal.sgml
[pg-mvcc-pin]: https://github.com/postgres/postgres/blob/724edf9bde9d356724ad384a2e196edc3c9f80f7/doc/src/sgml/mvcc.sgml
[pg-listen]: https://www.postgresql.org/docs/18/sql-listen.html
[pg-isolation]: https://www.postgresql.org/docs/18/transaction-iso.html
[pg-sequences]: https://www.postgresql.org/docs/18/functions-sequence.html
[pg-locks]: https://www.postgresql.org/docs/18/explicit-locking.html
[pg-select]: https://www.postgresql.org/docs/18/sql-select.html
[pg-reliability]: https://www.postgresql.org/docs/18/wal-reliability.html
[pg-wal-settings]: https://www.postgresql.org/docs/18/runtime-config-wal.html
[pg-dump]: https://www.postgresql.org/docs/18/backup-dump.html
[pg-pitr]: https://www.postgresql.org/docs/18/continuous-archiving.html
[pg-json]: https://www.postgresql.org/docs/18/datatype-json.html
[pg-search]: https://www.postgresql.org/docs/18/textsearch-controls.html
[pg-index]: https://www.postgresql.org/docs/18/sql-createindex.html
[tink]: https://developers.google.com/tink/streaming-aead
