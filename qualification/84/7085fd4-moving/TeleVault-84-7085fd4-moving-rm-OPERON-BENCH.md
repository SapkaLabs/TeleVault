# TeleVault #84 / PR #95: moving-state Restart Manager

**PASS, unforced application-scoped end-session while the native archive move was copying.** Operated November 21, 2026 on OPERON-BENCH. Full Windows sign-out/shutdown and forced cutoff remain untested and were not authorized. No independent window-message trace was used.

## Bench and artifact

- Windows 11 Pro 25H2 build 26200.9974, native x64, unelevated. Console session 1 was WTS Active, unlocked, `WinSta0\Default`. Exact bench/console, ZIP SHA-256, extracted EXE/DLL hashes and DLL ProductVersion were checked before each launch. The app loaded CoreCLR from the provisioned isolated SDK 11.0.100 x64 via `DOTNET_ROOT_X64`.
- Used the authorized native-only candidate `7085fd4357689be8698b35925652d86dd29c78d5` (not `fe8943a`). `TeleVault-84-7085fd4-win-x64-development.zip` SHA-256: `b12fb489418466a83514b95beb03a430c398c5beed4b260d799cf18bc4e04d3a`. `TeleVault.dll` ProductVersion: `1.0.0+7085fd4357689be8698b35925652d86dd29c78d5`.
- Extracted `TeleVault.exe` SHA-256 `ea2890d41fd42f4d3ed1bd156efc39e99fac5bcc62c4c4ac107588722565f946`; extracted `TeleVault.dll` SHA-256 `ceb036ba24e61853c6c75b205ec268337e6dade8d13009f0af5697d3441bedc5`.
- Fresh local fixed NTFS profile, source, and absent destination, with 83 GiB free before the accepted run. Payload: eight seeded regular files (480 MiB total) plus SQLite/archive metadata. Two synthetic offline chat sources, no credentials or real data.

## Shutdown gate and result

Native Settings opened the Windows folder picker. The confirmation displayed the exact synthetic source and destination. After confirming the move, the guard observed a foreground, candidate-owned **Moving archive** modal with a disabled parent and native label **Copying archive files…**; 40,894,464 bytes existed in a staged partial file, the destination was unpublished, and the locator still matched its source baseline. The guard rechecked the affected list and the copy gate immediately before `RmShutdown`.

Restart Manager registered one `RM_UNIQUE_PROCESS` from the already-held verified process handle, zero filenames and zero services. The affected list contained exactly the verified PID **3784**, creation FILETIME **134397373799184016**, and console session **1**, with no reboot reason. `RmShutdown` used flags **0**, returned **0** in 67.42 ms, and the process handle signaled with exit code **0** 56.06 ms after the call began. `RmStartSession`, registration, list checks and `RmEndSession` succeeded. No `RmRestart` or global shutdown operation was used.

## Recovery and cutover

| Checkpoint | Locator | Staging | Published destination |
|---|---|---|---|
| Before move | Original source | Absent | Absent |
| Immediately before unforced RM | Original source, unchanged | Partial bytes observed | Absent |
| After process exit | Original source, unchanged | Present with receipt | Absent |
| Clean same-profile relaunch and final tray Exit | Original source, unchanged | Present with receipt | Absent |

- Source manifest (database, marker files and eight payload files) matched byte-for-byte before and after the attempt. Both manifest CSVs have SHA-256 `e6ae9e8ce01b94161d0b40e8ff113a7d9b914cca3de7468e87bf30fd2c14662e`. Source WAL/SHM were absent after RM; writer and profile lock files were available for exclusive open if present.
- Clean relaunch activated the original archive; `integrity_check` returned `ok`, `foreign_key_check` returned zero, and both synthetic source IDs (`84000101`, `84000102`) and the logical payload SHA-256 (`a7e16e3ce07e6cc4065904d87d921109161764b996eaaa7ce9f7b6176e0ac0cb`) matched. Final tray Exit returned zero, and no TeleVault process remained. The unselected staging was left intact; retry-to-completion and post-publication interruption were not tested in this case.

Earlier chooser/confirmation setup attempts stopped before accepting any move and did not call Restart Manager; they were cleaned up without force. The accepted run used a fresh profile. The one bench-inspected PNG shows only the owner window’s recovered worker status; no progress image was taken so the timing gate could proceed without screenshot latency. No browser, account use, elevated operation, registry/startup change, force kill, or GitHub write was performed. Earlier #83 and #84 evidence was not modified.
