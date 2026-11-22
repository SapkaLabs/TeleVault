# Part 3 archive operation measurements

The [SQL inventory](part3-mvp-sql-inventory.md) describes the Part 2 baseline at 0f47fc31528fdea510bee38ce3b6080e0af518db. The baseline was measured in Release on Windows 11 Pro build 26300, Intel Core i9-14900K, .NET SDK 11.0.100. A single temporary synthetic SQLite file ran with WAL, synchronous FULL, foreign keys, FTS5 and the production connection and writer settings.

The fixture seeded 512 messages in one selected chat, then ran repeated read/write episodes in the same archive. Each episode created a connected synthetic account, discovered and selected its chat, captured a message with attachment metadata, checked reader pages, committed a synthetic media manifest and exercised retry and replay. Two episodes warmed up the application before sampling. Most rows have 25 measured calls. The first opening of the new file has one cold sample. Offline verification used that same empty archive before capture. The renewal row has three samples, each including a 10.4-second cancellation window and one renewal transaction.

Timings include synchronous operation completion and connection overhead. Reported percentiles use nearest rank. The observer records top-level SQLite statement starts with placeholders. The statement count excludes transaction control and SQLite-internal trigger and FTS statements, and includes issued connection and setup PRAGMAs. The trace includes the transaction statements. Test-only fixture preparation occurs outside the measured call. The timings include the observer's overhead.

`TryAttachPublishedOriginal` measures idempotent replay of a successful publication. `TryCommitMediaVerificationPublish` measures the initial attachment. `CommitLiveReplay` measures a delivery already committed. `RequireFreshAuthorization` first fences the assembled archive and then fences a single reconnected account on repeat invocations.

## Baseline

| Operation | Samples | SQL statements per call | Median (ms) | P95 (ms) |
| --- | ---: | ---: | ---: | ---: |
| CommitLive | 25 | 19 | 2.356 | 3.712 |
| CommitLiveReplay | 25 | 2 | 0.054 | 0.092 |
| CreateTelegramAccount | 25 | 6 | 1.484 | 1.990 |
| DeferMediaTransfer | 25 | 10 | 1.880 | 2.516 |
| FindAvailableOriginal | 25 | 2 | 4.930 | 6.389 |
| IsMediaStoreInitialized | 25 | 1 | 0.009 | 0.021 |
| IsTelegramSessionCurrent | 25 | 2 | 0.851 | 1.384 |
| MaintainBrowserReplay | 25 | 1 | 0.044 | 0.081 |
| MarkMediaStoreInitialized | 25 | 1 | 0.010 | 0.023 |
| MarkOriginalDamaged | 25 | 6 | 1.855 | 3.034 |
| MarkTelegramCaptureInterrupted | 25 | 10 | 1.580 | 2.226 |
| Open | 25 | 13 | 4.968 | 5.603 |
| OpenEmpty | 1 | 83 | 69.838 | 69.838 |
| ReadArchiveCursor | 25 | 1 | 4.687 | 6.455 |
| ReadArchiveJobs | 25 | 1 | 0.945 | 1.220 |
| ReadArchiveReplay | 25 | 3 | 0.942 | 1.867 |
| ReadLiveResume | 25 | 1 | 4.591 | 6.689 |
| ReadReaderAccounts | 25 | 1 | 4.537 | 6.929 |
| ReadReaderHistory | 25 | 3 | 1.209 | 2.309 |
| ReadReaderOriginal | 25 | 1 | 0.938 | 1.253 |
| ReadReaderOriginalChunk | 25 | 1 | 0.884 | 1.692 |
| ReadReaderPreferences | 25 | 1 | 0.901 | 1.789 |
| ReadReaderRoster | 25 | 2 | 2.959 | 5.087 |
| ReadReaderSnapshot | 25 | 5 | 1.496 | 2.685 |
| ReadReaderTimeline | 25 | 53 | 5.024 | 8.902 |
| ReadRetainedObservation | 25 | 2 | 1.148 | 2.129 |
| ReadRuntime | 25 | 6 | 0.031 | 0.090 |
| ReadSharedMedia | 25 | 4 | 1.361 | 2.509 |
| ReadTelegramAccount | 25 | 1 | 0.822 | 1.341 |
| ReadTelegramCaptureHealth | 25 | 1 | 0.861 | 1.634 |
| ReadTelegramCatalog | 25 | 2 | 0.876 | 1.175 |
| ReadTelegramLivePlan | 25 | 1 | 0.929 | 1.391 |
| ReadTelegramRegistration | 25 | 1 | 0.857 | 1.089 |
| ReadTelegramSetup | 25 | 2 | 0.934 | 1.402 |
| ReadTelegramWorkspaces | 25 | 1 | 0.807 | 1.275 |
| ReadWorkSnapshot | 25 | 2 | 0.957 | 1.229 |
| RecheckMediaStorage | 25 | 6 | 1.829 | 2.150 |
| RecoverBulkWork | 25 | 1 | 0.060 | 0.096 |
| RenewBulkClaimUntilAsync | 3 | 2 | 10406.151 | 10419.070 |
| RequireFreshAuthorization | 25 | 9..65 | 1.891 | 2.543 |
| RetryJob | 25 | 6 | 1.485 | 1.958 |
| RetryTelegramHistory | 25 | 9 | 1.912 | 4.041 |
| SaveReaderPreferences | 25 | 3 | 1.792 | 2.230 |
| ScheduleTelegramReconciliation | 25 | 2 | 0.077 | 0.104 |
| SearchReader | 25 | 7 | 2.347 | 5.055 |
| SuspendBulkWork | 25 | 7 | 1.660 | 1.998 |
| TryApplyTelegramPolicy | 25 | 6 | 1.431 | 1.971 |
| TryAttachPublishedOriginal | 25 | 1 | 0.154 | 0.223 |
| TryClaimMediaTransfer | 25 | 11 | 1.921 | 2.347 |
| TryClaimMediaTransferPressure | 25 | 9 | 1.871 | 3.163 |
| TryClaimTelegramHistory | 25 | 9 | 1.729 | 2.145 |
| TryCommitMediaChunk | 25 | 10 | 1.525 | 2.996 |
| TryCommitMediaVerification | 25 | 9 | 1.441 | 2.234 |
| TryCommitMediaVerificationPublish | 25 | 8 | 1.677 | 4.641 |
| TryCommitTelegramHistory | 25 | 9 | 1.959 | 2.372 |
| TryPublishTelegramDiscovery | 25 | 8 | 1.563 | 2.077 |
| TrySaveTelegramAuthorization | 25 | 17 | 1.990 | 2.245 |
| TrySaveTelegramRegistration | 25 | 7 | 1.866 | 2.170 |
| TrySetTelegramSelection | 25 | 19 | 1.958 | 2.611 |
| VerifyOfflineSnapshot | 25 | 9 | 2.545 | 2.846 |

The 48-message timeline issued 53 statements. The trace shows one attachment lookup per displayed observation. The replacement can fetch attachments for the page's observation IDs in one scoped query and group the bounded results in memory.
