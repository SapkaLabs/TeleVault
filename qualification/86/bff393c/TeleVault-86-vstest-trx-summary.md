# TeleVault #86 sanitized VSTest TRX summary

VSTest 18.12.0 x64, actual exit 0. Expected and observed counts were 69. TRX recorded 69 executed, 69 passed, 0 failed and 0 not executed.

Start UTC 2026-11-21T22:43:25.8610217+00:00

Finish UTC 2026-11-21T22:43:41.6816694+00:00

Raw TRX SHA-256 d2385c76fc39034dc82e7482bdeec957523040e7c77b48518e91a8740614baa7

| Area | Passing assertions |
| --- | --- |
| Rust cutover, retained revisions, checkpoint and original | CopiesRustArchiveWithWalAndReadsItsOriginalFromTheVerifiedDestination checked that copying the WAL-backed archive preserved retained observations, search index and original metadata, reopened receipt and position 6, returned the exact 52 synthetic bytes for the bound scope, and denied the wrong scope. The restore fenced prior authorization and preserved retained data. OpensExistingArchiveWithoutResettingCheckpoint and CommitsEveryOutcomeAndRetainsRepeatedEditsAcrossRestart cover reopen and edits. |
| Authorization and account isolation | AuthorizedBrowserCommandsContinueTheSameCodeAndPasswordAttempt, LaunchIsOneUseAndAnExpiredOrPreviouslyIssuedGrantCannotCommit, CaptureRecordsBindToArchiveAccountAndPurposeAcrossReauthorization and ReaderWireContractKeepsOverlappingAccountHistorySearchAndOriginalsScoped. |
| Restart, media staging and replay | BackfillRestartsAtTheCommittedPageAndPreservesTheLiveProjection, StageCanResumeAtLastCommittedOffsetAfterUncommittedWrites, InterruptedStagingAndPublishedButUnattachedOriginalRecoverByTheSameKey and EventStreamReplaysCommittedChangesAndClosesAfterGrantRevocation. |
| Storage pressure and retry | StoragePressureRequiresTheResumeMarginForOnlyTheScopedJob, InterruptedAttemptAndRetryBudgetSurviveRestart, FailureAtPublicationRollsBackTheEntireIntakeAndCanRetry and InitialSetupCanRetryAfterWritingTheStoreMarker. |

## Passed tests by class

### ArchiveMediaTransferTests (5)

- InterruptedAttemptAndRetryBudgetSurviveRestart
- InterruptedStagingAndPublishedButUnattachedOriginalRecoverByTheSameKey
- LiveCaptureCommitsWhileAnOriginalIsWaitingOnItsSource
- RefreshedTelegramReferenceMustPreserveTheIntendedFileAndVariant
- StoragePressureRequiresTheResumeMarginForOnlyTheScopedJob

### ArchiveRecoveryCopyTests (4)

- ArchiveMustBeStoppedAndExistingDestinationMustMatch
- DetectsWrongIdentityAndNeverPublishesACopy
- RejectsAnExistingNonprivateStagingDirectoryBeforeWritingArchiveData
- VerifiedCopyPreservesSourceAndCanResumeAfterAnInterruptedFile

### ArchiveReplayTests (2)

- CountAndAgePruningAdvanceTheRetainedFloorWithoutDeletingAccountState
- HealthyReopenRetainsEpochAndOnlyReturnsRequestedWorkspaceEvents

### ArchiveWorkerHostTests (2)

- FailedDrainDisposesRunAndPreventsRestart
- StopDrainsBeforeAllowingAnotherRun

### BrowserWorkerTests (4)

- AuthorizedBrowserCommandsContinueTheSameCodeAndPasswordAttempt
- EventStreamReplaysCommittedChangesAndClosesAfterGrantRevocation
- LoopbackBootstrapAndTelegramSetupUseTheExistingWireContract
- ReaderWireContractKeepsOverlappingAccountHistorySearchAndOriginalsScoped

### LocalMediaStoreTests (6)

- ArchivedOriginalRangeRequiresItsWorkspaceAndAccountAndMustBeAvailable
- ManifestRejectsMissingBytesAndUnsafeKeys
- MissingOrWrongStoreNeverCreatesAnEmptyReplacement
- RefusesCorruptAndConflictingOriginalsWithoutReplacingThem
- ReopenRecoversVerifiedPublicationAndReadsOnlyRequestedBytes
- StageCanResumeAtLastCommittedOffsetAfterUncommittedWrites

### OwnerBrowserAccessTests (4)

- EventStreamsShareTheGrantLimitAndAreSignaledOnRevocation
- LaunchIsOneUseAndAnExpiredOrPreviouslyIssuedGrantCannotCommit
- PendingBootstrapsAndLiveGrantsHaveIndependentCapacityLimits
- RevocationAndShutdownInvalidatePreviouslyAuthorizedHandles

### RustArchiveCutoverTests (1)

- CopiesRustArchiveWithWalAndReadsItsOriginalFromTheVerifiedDestination

### SqliteArchiveMetadataTests (6)

- ExistingArchiveCannotHaveTwoConcurrentWriters
- FreshArchiveIsCompatibleWithTheDeclaredRuntime
- InitialSetupCanRetryAfterWritingTheStoreMarker
- OpensExistingArchiveWithoutResettingCheckpoint
- PreviouslyConfiguredArchiveDoesNotRecreateMissingDatabase
- RefusesFutureSchemaWithoutChangingDatabase

### SqliteCaptureArchiveTests (4)

- CommitsEveryOutcomeAndRetainsRepeatedEditsAcrossRestart
- FailureAtPublicationRollsBackTheEntireIntakeAndCanRetry
- RejectsStaleAuthoritiesAndRecordsAGapWithoutReplacingTheRecoveryVector
- RetainsConflictingEvidenceWithoutResurrectingADeletion

### SqliteTelegramAuthorizationTests (3)

- AccountEventAndCaptureAuthorityRollBackTogether
- ReadsAndWritesRustAuthorizationRecordShape
- StaleReplyCannotReactivateOneAccountOrChangeAnother

### TelegramAccountsTests (8)

- AReopenedChallengeKeepsItsAttemptAndMountsTheExistingSession
- BackfillRestartsAtTheCommittedPageAndPreservesTheLiveProjection
- CancelFencesLateAuthorizationAndRetriesRemoteRevocation
- ChallengeFailuresCanBeRetriedAndPauseSurvivesVerifiedRestart
- ChannelPositionAndPeerCacheRecoverTogetherWithoutReplacingTheCommonPosition
- DiscoveryAndReselectionStayScopedAndFenceAnInFlightPage
- LiveDifferenceRestartsFromTheCommittedPositionAfterAnInFlightPageIsFenced
- TooOldCursorReseedsOnlyWithDurableGapAndReconciliation

### TelegramDifferenceTests (5)

- ChannelSnapshotDoesNotAdvanceThePositionAndKnownDeleteStaysScoped
- CommonDifferencePreservesBothTransitionsAtOnePositionAndUnresolvedDeletion
- HistoryKeepsAnUpperBoundAndRejectsARepeatedPage
- ReadsTheRustCursorAndPreservesIndependentPositionsAndHoles
- RenewalOfTheSameDocumentLeavesMessageIdentityStable

### WindowsArchiveProfileTests (4)

- InterruptedRestoreKeepsWorkerOfflineUntilVerifiedSelectionIsCommitted
- OfflineCopyKeepsSelectionAndMoveSwitchesOnlyToTheVerifiedDirectory
- RestoredCopyCanBeSelectedInAFreshProfile
- WorkerOpensSavedArchiveAndRefusesToRecreateAMissingOne

### WindowsTelegramRegistrationTests (2)

- DoesNotPublishARevisionWhenProtectedStorageRejectsTheWrite
- ReplacesOnlyARegistrationWithoutDependentAccounts

### WindowsTelegramSessionTests (5)

- CaptureRecordsBindToArchiveAccountAndPurposeAcrossReauthorization
- DeniedReplacementPreservesThePreviousFileAndLatchesTheFailure
- RechecksGenerationImmediatelyBeforePublishing
- ReopensActualBytesForOnlyTheBoundOwner
- ReopensProtectedChallengeAndRemovesRevokedFiles

### WTelegramAccountClientTests (4)

- AdvertisesOnlyTelegramSuppliedResendTiming
- CommandsRequiringAChallengeFailBeforeConnecting
- ConvertsKnownRpcFailuresToSafeOutcomes
- DialogDiscoveryKeepsUsersAndGroupsWithTheSameNumericIdSeparate
