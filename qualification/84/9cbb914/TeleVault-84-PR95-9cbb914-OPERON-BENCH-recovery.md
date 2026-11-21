# TeleVault #84 / PR #95: preserved synthetic recovery

**Archive cutover verified read-only; GUI worker checks incomplete.** The prior retry already published the archive. No app or browser was launched during this follow-up, and the prior test state, logs, routes, and Windows session were left in place.

## Bench and candidate

- Rechecked November 21, 2026 at 12:52:57 UTC: `OPERON-BENCH`, Windows 11 Pro 25H2 x64, build `26200.9974`. Local console session 1 was Active, with `WinSta0\Default` as the input desktop. The staged isolated SDK listed `11.0.100`.
- Commit `9cbb914db24fcf56f5938140140ddc000e6122eb`; ZIP SHA-256 `acc8a8ce2a855315ae3cc8c260d45699f47b4a685682ea92fa4bcf78af51ff10`. The ZIP, EXE, app DLL and worker DLL hashes matched readiness; both DLLs reported ProductVersion `1.0.0+9cbb914db24fcf56f5938140140ddc000e6122eb`.
- No TeleVault, prior runner, route helper, or prior disposable Edge process was found. Windows Shell resolved HTTP and HTTPS to installed Edge (`MSEdgeHTM`); there was no per-user override or prior-run route. The prior log records restored commands and unchanged UserChoice after both dispatches. It separately reports only `0/5` pre-existing Edge process identities preserved at cleanup. The cause and impact on old browser windows are unknown; no residual route change was found.

## Prior interruption and retry

- The retained cutoff record identifies the held process and owned copy modal, unchanged locator, unpublished destination, and `20,578,304` partial bytes at the gate. It records cutoff at `12:47:55.4240199 UTC`, successful process wait, and exit code `84`.
- The post-cutoff evidence records a matching `21,364,736`-byte partial prefix, the original source still selected with the same store identity, and no published destination. The before- and after-cutoff source inventory CSVs are byte-identical. Original locator SHA-256: `4dc502e7ec75e12408a76c8951c69f4ef6a98ef518e36ae75148a5184278a2ba`. The prefix cannot be independently rehashed now because the stage no longer exists.
- The prior retry reopened the same profile on the source with the worker running and confirmed the same native move target. The updated locator was written at `12:48:01 UTC`. The prior harness timed out waiting for **Archive worker stopped**, then logged normal tray Exit code `0` at `12:48:22 UTC`; it marked predicates and cleanup incomplete. Immediate post-move stopped state, explicit Start on the destination, and a clean relaunch and Start afterward remain unverified.

## Independently verified final state

- The locator selects the exact published target and agrees with both archives on store identity. Current locator SHA-256: `78133fee4c260e1517cda87823d945b7da4b0f6b4cdbdcb291269ab2ee2d3ee5`. Move-staging sibling and partial files are absent; the published receipt is present.
- All 13 inventoried files in each archive match pre-cutoff byte counts and SHA-256, including the database, identity markers, receipt, and eight media originals totaling `503,316,480` bytes per archive; none were missing or unexpected.
- Immutable read-only SQLite checks passed on the baseline snapshot, post-cutoff snapshot, retained source, and published destination: `integrity_check=ok`, zero foreign-key violations, the two expected synthetic source rows, and logical SHA-256 `a7e16e3ce07e6cc4065904d87d921109161764b996eaaa7ce9f7b6176e0ac0cb`. Both current archives had no SQLite sidecars before or after the checks. Profile and both writer lock files opened for exclusive read and handles were released.
- No synthetic screenshots were retained in the identified run. None were taken during this preservation pass. This report contains no raw logs, browser URLs, archive/profile paths, archive files, or credentials.
