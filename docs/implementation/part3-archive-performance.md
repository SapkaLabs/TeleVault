# Part 3 archive operation measurements

The [SQL inventory](part3-mvp-sql-inventory.md) describes the Part 2 baseline at 0f47fc31528fdea510bee38ce3b6080e0af518db. The baseline was measured in Release on Windows 11 Pro build 26300, Intel Core i9-14900K, .NET SDK 11.0.100. A single temporary synthetic SQLite file ran with WAL, synchronous FULL, foreign keys, FTS5 and the production connection and writer settings.

The fixture seeded 512 messages in one selected chat, then ran repeated read/write episodes in the same archive. Each episode created a connected synthetic account, discovered and selected its chat, captured a message with attachment metadata, checked reader pages, committed a synthetic media manifest and exercised retry and replay. Two episodes warmed up the application before sampling. Most rows have 25 measured calls. The first opening of the new file has one cold sample. Offline verification used that same empty archive before capture. The renewal row has three samples, each including a 10.4-second cancellation window and one renewal transaction.

Timings include synchronous operation completion and connection overhead. Reported percentiles use nearest rank. The observer records top-level SQLite statement starts with placeholders. The statement count excludes transaction control and SQLite-internal trigger and FTS statements, and includes issued connection and setup PRAGMAs. The trace includes the transaction statements. Test-only fixture preparation occurs outside the measured call. The timings include the observer's overhead.

`TryAttachPublishedOriginal` measures idempotent replay of a successful publication. `TryCommitMediaVerificationPublish` measures the initial attachment. `CommitLiveReplay` measures a delivery already committed. `RequireFreshAuthorization` first fences the assembled archive and then fences a single reconnected account on repeat invocations.

The same fixture and observer ran against the replacement on the same machine. The reader now reuses one read-only connection and starts a deferred snapshot per operation. Statement starts during native connection opening, before the observer attaches, are excluded from both counts. The two logs show the first measured invocation per operation.

- [Part 2 SQLite SQL trace](evidence/part3-baseline-statements.sql)
- [EF Core SQLite SQL trace](evidence/part3-final-statements.sql)

## Before and after

All timings are milliseconds. Each cell lists statement count, median and P95. There were 25 samples per operation except OpenEmpty (one) and RenewBulkClaimUntilAsync (three).

| Operation | MVP statements / median / P95 | EF Core statements / median / P95 | Review of any slower timing |
| --- | ---: | ---: | --- |
| CommitLive | 19 / 2.356 / 3.712 | 20 / 8.136 / 10.310 | EF flushes the scoped identity, observation, projection, job and receipt graph together. Existing messages are loaded per batch. |
| CommitLiveReplay | 2 / 0.054 / 0.092 | 2 / 0.975 / 1.358 | Two statements still fence ownership and check delivery. EF creates a writer context and materializes the batch record. |
| CreateTelegramAccount | 6 / 1.484 / 1.990 | 14 / 4.842 / 6.229 | The write creates the account, control, session, policy, grant and audit records. |
| DeferMediaTransfer | 10 / 1.880 / 2.516 | 10 / 6.039 / 6.997 | EF materializes and checks the token, job and acquisition before committing the state change. |
| FindAvailableOriginal | 2 / 4.930 / 6.389 | 2 / 1.142 / 1.425 |  |
| IsMediaStoreInitialized | 1 / 0.009 / 0.021 | 1 / 0.380 / 0.461 | The singleton read uses an EF read snapshot. |
| IsTelegramSessionCurrent | 2 / 0.851 / 1.384 | 2 / 0.620 / 0.921 |  |
| MaintainBrowserReplay | 1 / 0.044 / 0.081 | 2 / 0.704 / 0.921 | A scoped ledger read supplies floor and high-water before checking expiry. |
| MarkMediaStoreInitialized | 1 / 0.010 / 0.023 | 1 / 0.391 / 0.446 | EF reads the tracked singleton before deciding whether to update it. |
| MarkOriginalDamaged | 6 / 1.855 / 3.034 | 8 / 4.438 / 5.014 | The scoped lookup and job read precede tracked acquisition and job writes. |
| MarkTelegramCaptureInterrupted | 10 / 1.580 / 2.226 | 13 / 5.141 / 6.168 | The transaction creates typed coverage and reconciliation jobs after checking authority. |
| Open | 13 / 4.968 / 5.603 | 17 / 10.794 / 22.432 | Preflight checks the EF migration ledger and archive identity both before and after taking the writer lease. |
| OpenEmpty | 83 / 69.838 / 69.838 | 116 / 1692.305 / 1692.305 | The single cold sample includes EF model initialization, migration history, owner/workspace seeds and FTS5 setup. |
| ReadArchiveCursor | 1 / 4.687 / 6.455 | 1 / 0.718 / 0.927 |  |
| ReadArchiveJobs | 1 / 0.945 / 1.220 | 1 / 1.269 / 1.459 | The bounded query joins durable account grants and scoped media state. |
| ReadArchiveReplay | 3 / 0.942 / 1.867 | 3 / 1.515 / 1.808 | Pruning and replay share one write transaction. Replay filters by granted accounts. |
| ReadLiveResume | 1 / 4.591 / 6.689 | 1 / 0.515 / 0.660 |  |
| ReadReaderAccounts | 1 / 4.537 / 6.929 | 1 / 0.659 / 0.800 |  |
| ReadReaderHistory | 3 / 1.209 / 2.309 | 3 / 3.031 / 3.508 | The scoped history projection joins the message and receipt, then batches attachments for the page. |
| ReadReaderOriginal | 1 / 0.938 / 1.253 | 1 / 0.768 / 1.033 |  |
| ReadReaderOriginalChunk | 1 / 0.884 / 1.692 | 1 / 0.800 / 1.093 |  |
| ReadReaderPreferences | 1 / 0.901 / 1.789 | 1 / 0.559 / 0.798 |  |
| ReadReaderRoster | 2 / 2.959 / 5.087 | 3 / 1.726 / 1.922 |  |
| ReadReaderSnapshot | 5 / 1.496 / 2.685 | 5 / 3.407 / 3.960 | The five-statement snapshot joins durable grants and the scoped conversation projection. |
| ReadReaderTimeline | 53 / 5.024 / 8.902 | 6 / 5.829 / 6.365 | Batching attachments reduces 53 statements to six and improves P95. The median includes the scoped EF history-count projection. |
| ReadRetainedObservation | 2 / 1.148 / 2.129 | 2 / 1.380 / 1.633 | The scoped lookup verifies retained evidence through the search projection. Median rose and P95 fell. |
| ReadRuntime | 6 / 0.031 / 0.090 | 6 / 0.094 / 0.109 | All six native statements are identical. Both measured differences are below 0.07 ms. |
| ReadSharedMedia | 4 / 1.361 / 2.509 | 4 / 3.167 / 3.640 | EF loads a bounded observation page and batches its attachments and availability. |
| ReadTelegramAccount | 1 / 0.822 / 1.341 | 1 / 0.534 / 0.632 |  |
| ReadTelegramCaptureHealth | 1 / 0.861 / 1.634 | 1 / 0.790 / 0.955 |  |
| ReadTelegramCatalog | 2 / 0.876 / 1.175 | 2 / 0.830 / 1.008 |  |
| ReadTelegramLivePlan | 1 / 0.929 / 1.391 | 2 / 0.831 / 1.080 |  |
| ReadTelegramRegistration | 1 / 0.857 / 1.089 | 1 / 0.386 / 0.654 |  |
| ReadTelegramSetup | 2 / 0.934 / 1.402 | 2 / 0.895 / 1.112 |  |
| ReadTelegramWorkspaces | 1 / 0.807 / 1.275 | 1 / 0.346 / 0.445 |  |
| ReadWorkSnapshot | 2 / 0.957 / 1.229 | 2 / 1.346 / 1.522 | The job query joins durable grants and availability and reads the cursor in the same snapshot. |
| ReadWorkspaceAccess | New operation | 2 / 0.748 / 0.901 |  |
| RebuildProjections | New operation | 1033 / 100.203 / 116.771 |  |
| RecheckMediaStorage | 6 / 1.829 / 2.150 | 7 / 5.248 / 5.639 | The scoped job/acquisition read precedes a separate installation reservation aggregate. |
| RecoverBulkWork | 1 / 0.060 / 0.096 | 1 / 1.333 / 1.481 | The unchanged no-work statement uses a writer context with attempt and expiry checks. |
| RenewBulkClaimUntilAsync | 2 / 10406.151 / 10419.070 | 3 / 10412.468 / 10413.279 | Three samples include a 10.4-second cancellation interval. Renewal validates the current attempt before updating it. |
| RequireFreshAuthorization | 9..65 / 1.891 / 2.543 | 35..91 / 4.780 / 6.823 | Normalized sessions and control rows update separately. Attempt, reservation and job resets now use set-based updates. |
| RetryJob | 6 / 1.485 / 1.958 | 6 / 4.439 / 7.461 | The same statement count covers durable grants, tracked job/control records and committed notification. |
| RetryTelegramHistory | 9 / 1.912 / 4.041 | 10 / 5.631 / 6.269 | The scoped claim, peer and cursor are checked before the attempt/work update. |
| SaveReaderPreferences | 3 / 1.792 / 2.230 | 2 / 2.808 / 3.564 | The key includes the application user. Tracked settings reduce three statements to two. |
| ScheduleTelegramReconciliation | 2 / 0.077 / 0.104 | 2 / 0.961 / 1.280 | The no-new-job case still runs two statements with writer snapshot and EF predicate work. |
| SearchReader | 7 / 2.347 / 5.055 | 5 / 3.919 / 4.337 | EF admits account/chat scope before FTS5 runs. Five statements and lower P95 accompany a higher median. |
| SuspendBulkWork | 7 / 1.660 / 1.998 | 7 / 3.991 / 6.027 | Set-based work and reservation resets run inside a writer context with a durable notification. |
| TryApplyTelegramPolicy | 6 / 1.431 / 1.971 | 7 / 3.518 / 4.142 | Authority and desired policy are read separately before applying the revision and notifying. |
| TryAttachPublishedOriginal | 1 / 0.154 / 0.223 | 3 / 1.479 / 1.879 | Publication replay verifies acquisition, successful attempt and completed job by their scoped keys. |
| TryClaimMediaTransfer | 11 / 1.921 / 2.347 | 16 / 7.773 / 8.782 | Claiming reads job, acquisition, reservations and protected peers, then creates the attempt and a blob identity for new transfers. |
| TryClaimMediaTransferPressure | 9 / 1.871 / 3.163 | 9 / 5.987 / 7.046 | The scoped job read and reservation checks precede the tracked pressure and notification writes. |
| TryClaimTelegramHistory | 9 / 1.729 / 2.145 | 13 / 5.865 / 6.922 | The shared operations check installation capacity, account ownership and backfill occupancy before claiming. |
| TryCommitMediaChunk | 10 / 1.525 / 2.996 | 11 / 5.811 / 6.766 | EF appends a chunk, updates acquisition, job and attempt together and appends the notification. |
| TryCommitMediaVerification | 9 / 1.441 / 2.234 | 10 / 5.688 / 6.997 | EF materializes and fences the distinct attempt and acquisition records before advancing verification. |
| TryCommitMediaVerificationPublish | 8 / 1.677 / 4.641 | 10 / 5.433 / 7.112 | The final phase fences the token and publishes the verified reference, attempt result and notification. |
| TryCommitTelegramHistory | 9 / 1.959 / 2.372 | 12 / 6.231 / 6.850 | Cursor and peer checks bind the page to its claim before tracked cursor, job and attempt writes. |
| TryPublishTelegramDiscovery | 8 / 1.563 / 2.077 | 10 / 3.906 / 5.039 | New peers allocate a scope-local peer ID and separate FTS row ID. One lookup fetches existing peers for the batch. |
| TrySaveTelegramAuthorization | 17 / 1.990 / 2.245 | 18 / 6.939 / 8.243 | Session, identity binding, control, audit and notifications commit together. Binding uses an indexed column. |
| TrySaveTelegramRegistration | 7 / 1.866 / 2.170 | 10 / 3.369 / 6.200 | The write stores a registration reference, audit event and workspace notification. |
| TrySetTelegramSelection | 19 / 1.958 / 2.611 | 21 / 6.924 / 8.663 | The transaction adds policy/selection provenance, updates the account and reconciles work. |
| VerifyOfflineSnapshot | 9 / 2.545 / 2.846 | 11 / 7.182 / 19.933 | Preflight checks migration history and archive identity before the integrity and foreign-key checks. |

## Query and write review

- **Capture and policy.** Account and peer keys bound the initial queries. The batch loads existing message identity and current state together. A repeated transition uses the scoped history index and exact source identity. The tracked graph flushes once per normal batch. A synthetic failure at notification insertion rolls back the batch.
- **Reader and FTS5.** Timeline, history and shared media use scoped keyset paging. Reads use no tracking. Attachments for each bounded page are fetched together. Parameterized provider SQL uses FTS5 for matches and snippets after joining term indexes to owned projection rows.
- **Ownership, work and media.** Claim, completion and retry check durable generation, control/policy and attempt identity in the relevant transaction. Media transfers finish outside the write that records progress or publishes the reference. Installation-wide running-job and reservation queries return capacity facts.
- **Notifications and authorization.** A reader view and high-water mark share a deferred snapshot. Pruning advances the floor inside replay or mutation. Workspace/account grant indexes supply reader and work admission. Security audit inserts share the account or registration write.
- **Startup and rebuild.** Startup checks the format, migration ledger and archive identity before write setup. The migration fault test observes schema rollback and retries successfully. The offline rebuild walks at most 512 eligible observations per page within a transaction and clears tracking after each page. The provider rebuilds its term indexes from the resulting projections.
