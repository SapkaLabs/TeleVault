# TeleVault #80 Hyper-V detach and reattachment

The same synthetic archive opened before and after removal of its physical guest disk. The VM boot disk stayed attached throughout. The test VHDX was detached at the end. [Host attachment and checksum record](hyperv-transitions.json)

- Candidate source `7de4f3f3d516f05adb61125a8d882bc62fd5cde3`
- App ZIP SHA-256 `85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef`
- OPERON-BENCH, Windows 11 Pro 25H2 x64 build `26200.9974`, ordinary unlocked WinSta0 Default session 1

| Checkpoint | Observed behavior | Bench evidence |
| --- | --- | --- |
| Attached at D: | Offline restore exited 0 and preserved the original and Rust source hashes. The worker used SQLite and WAL on D: and released them on close. | [Report](TeleVault-80-7de4f3f-hyperv-attached-checkpoint.md) · [Inspected screenshot](TeleVault-80-7de4f3f-hyperv-attached-worker-running.png) |
| Disk detached | D: and its disk and volume IDs disappeared. The same profile refused startup, preserved its locator and created no fallback. Desktop close exited 0. | [Report](TeleVault-80-7de4f3f-hyperv-detached-report.md) · [Inspected screenshot](TeleVault-80-7de4f3f-hyperv-detached-refusal.png) |
| Same disk reattached at D: | The same profile reopened the selected archive and used SQLite/WAL on D:. Normal close exited 0. The database matched byte-for-byte, all 45 table fingerprints matched, and SQLite integrity and foreign-key checks passed. | [Report](TeleVault-80-7de4f3f-hyperv-recovered-report.md) · [Inspected screenshot](TeleVault-80-7de4f3f-hyperv-recovered-worker-running.png) |

Windows reported **Warning / Full Repair Needed** before the first launch and after the final close on this disposable volume. The fixture was left in that state. SQLite integrity, file hashes, and restored media passed independently at the observed checkpoints.
