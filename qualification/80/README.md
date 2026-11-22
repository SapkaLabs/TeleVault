# TeleVault #80 Windows archive recovery qualification

The replacement candidate `7de4f3f3d516f05adb61125a8d882bc62fd5cde3` passed the ordinary-session Windows requalification. See the [updated bench report](7de4f3f/TeleVault-80-7de4f3f-summary.md), [writer refusal](7de4f3f/TeleVault-80-7de4f3f-identity-B-while-A-refusal.png), and [startup after release](7de4f3f/TeleVault-80-7de4f3f-identity-B-recovery.png). The replacement build also passed [native full-disk and detached-volume recovery checks](native-verification.md).

## Previous candidate

OPERON-BENCH ran Windows 11 Pro 25H2 x64 build 26200.9711. Before each run and app launch, the bench confirmed active session 1 on the unlocked `WinSta0\Default` desktop and verified the app ZIP.

- Source `eb115be2d530011f7d28a8b687d145b8d341fc17`
- App ZIP SHA-256 `9c3085cf0defba4867b3ba1653550c7e57e2bf750e4cd6e8069c9f482986536c`
- SDK 11.0.100 and .NET 11.0.0 shared frameworks
- 27 tests passed with zero skipped using the clean test harness and the exact published worker DLL. The Rust fixture came from `f108a002af943f5d6628ce8cdd85c2483a0ba91b`. [Sanitized results and checksums](TeleVault-80-eb115be-trx-summary.json)

Fresh startup, offline restore, retry after an interrupted restore, missing folder and synthetic missing drive-letter recovery all passed. The stopped Rust source database and WAL kept their SHA-256 hashes. The restored media bytes matched the fixture. The CLI refused nonprivate staging before copying any archive data and refused a malformed identity before publishing a copy.

A supplemental Windows terminal run on PCMAIN used the same candidate ZIP and verified worker DLL. The packaged SQLite 3.53.4 library (SHA-256 `6ad8e149f8ce3ed3716402b4b3a2268ebbdc7b64391b5fafed747e03bb1b9418`) reported WAL mode, `synchronous=FULL` (2), foreign-key enforcement, and working FTS5. The existing runtime assertion passed. The same test process returned [the packaged library compile options](sqlite-compile-options.txt), including `ENABLE_FTS5` and `THREADSAFE=1`.

A supplemental OPERON-BENCH run replaced the executable folder with a fresh extraction of the same verified ZIP. The original bytes, recovered database hash and fingerprints for all 45 recovered tables, store marker, and selected folder matched before and after replacement. The worker opened the selected archive and closed with exit code 0. [Sanitized replacement report](TeleVault-80-eb115be-replacement-result.md)

The native full-disk and detached-volume checks remain pending. The bench token lacked `SeManageVolumePrivilege` to attach an isolated Windows VHD.

## Checked captures

The bench inspected nine window-only captures for legibility and privacy. They contain synthetic profile states.

| Scenario | Evidence |
| --- | --- |
| Fresh startup and Rust restore | [Fresh running](TeleVault-80-eb115be-fresh-running.png) · [Restored running](TeleVault-80-eb115be-restored-running.png) |
| Missing folder | [Refused startup](TeleVault-80-eb115be-missing-folder-refusal.png) · [Recovered](TeleVault-80-eb115be-missing-folder-recovered.png) |
| Interrupted restore | [Refused startup](TeleVault-80-eb115be-interrupted-restore-refusal.png) · [Recovered](TeleVault-80-eb115be-interrupted-restore-recovered.png) |
| Missing mapped drive | [Refused startup](TeleVault-80-eb115be-missing-mapped-drive-refusal.png) · [Recovered](TeleVault-80-eb115be-missing-mapped-drive-recovered.png) |
| Executable-folder replacement | [Recovered archive running after replacement](TeleVault-80-eb115be-post-replacement.png) |
