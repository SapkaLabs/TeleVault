# TeleVault #82 / draft PR #96 — Windows synthetic qualification

**PASS: 68 executed, 68 passed, 0 failed, 0 skipped, 0 inconclusive.**

- Bench: OPERON-BENCH, Microsoft Windows 11 Pro build 26200, x64; preflight verified WTSActive console session 1; WinSta0\Default; input desktop Default (active and unlocked).
- Run: 2026-11-21T11:28:14.6001029+00:00 through 2026-11-21T11:28:26.6479211+00:00; 11.984 s wall time, 9 s VSTest-reported test duration, exit 0, no stderr output.
- Toolchain: provisioned x64 .NET SDK 11.0.100 via DOTNET_ROOT_X64; VSTest 18.12.0 x64 ran only the bundled net11.0 TeleVault.Worker.Tests.dll. No restore, rebuild, or application launch.
- Fixture: extracted to fresh local NTFS scratch. TELEVAULT_RUST_REFERENCE_ARCHIVE pointed to rust-reference/archive; the bundle supplied media/staging, so no staging directory was created.
- Scope: fake Telegram clients and loopback HTTP only. The VSTest/testhost TCP checks observed no non-loopback endpoint in 108 polls (periodic observation, not packet capture or a system-wide audit). No app/browser windows, interactive captures, real Telegram connections, sign-out, reboot, or GitHub writes. Separate #84 interactive work was left alone.

## Artifact identity

ProductVersion 1.0.0+56335f046b043f14426da7dc118ad8c372d37e5a was required and verified for the app DLL, both Worker DLL copies, and the test DLL before VSTest.

| Artifact | SHA-256 |
| --- | --- |
| TeleVault-82-56335f0-qualification.zip | 904e13bf86361ea4a594a451a570d9e436ff26fe83a45a121c12c4d43dd8f37d |
| TeleVault-win-x64-development.zip | 547b3402a9bb2622afc98d7da840052c37c777d93bf31f4bfb52905c4d54a737 |
| Candidate TeleVault.dll (recorded digest) | 67874ddc05a9b1ac287552beee6be93a734cbff5daaff8c817b765ea5c87960f |
| Candidate and harness TeleVault.Worker.dll (identical) | 522e288f2eabc92a85f59c6bd5ab2664d8220809d5e7f375b5a2a10d267b2dc5 |
| TeleVault.Worker.Tests.dll | dfc42f7a8bd9bc3d406b30dbfa3beb279f42f766eabaed1e3b938ef6adc5ffb7 |

## Focused findings

| Focus | Passing evidence |
| --- | --- |
| Restart, retry budget and ownership | InterruptedAttemptAndRetryBudgetSurviveRestart: rejects stale attempts and wrong-workspace retry, preserves the retry budget across reopen, and accepts only a valid retry with a new attempt ID and the same object key. |
| Interrupted original publication and scope | InterruptedStagingAndPublishedButUnattachedOriginalRecoverByTheSameKey; ArchivedOriginalRangeRequiresItsWorkspaceAndAccountAndMustBeAvailable: staged or moved-but-unattached bytes do not become readable prematurely; recovery keeps the key and publication/read enforce the proper scope. |
| Live capture while bulk media waits | LiveCaptureCommitsWhileAnOriginalIsWaitingOnItsSource: live receipt advanced while the synthetic media source remained blocked. |
| Missing-original integrity repair | InterruptedStagingAndPublishedButUnattachedOriginalRecoverByTheSameKey: an out-of-scope read did not alter the job; the in-scope missing-file read removed availability, marked NeedsAttention/IntegrityRepair, and blocked ordinary retry. This verifies repair classification, not repair completion. |
| Authorized snapshot, SSE replay and revocation | EventStreamReplaysCommittedChangesAndClosesAfterGrantRevocation: an authorized snapshot supplied the cursor, SSE replayed a committed event after it, and grant revocation closed the stream and made subsequent snapshot access unauthorized. |
| Bounded slow replay and retention | CountAndAgePruningAdvanceTheRetainedFloorWithoutDeletingAccountState: returned SlowReader for an over-limit replay, enforced the 10,000-row count bound, pruned aged entries, and advanced the floor without deleting account state. HealthyReopenRetainsEpochAndOnlyReturnsRequestedWorkspaceEvents additionally covered epoch, scope, and invalid cursor rejection. |

The companion VSTest summary contains all 68 test names, outcomes, and timings, derived from the raw TRX. Raw TRX and logs were retained locally, not transferred.
