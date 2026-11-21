# TeleVault #84 — Windows Restart Manager qualification

**Result: PASS, 4/4 application-level cases on OPERON-BENCH, November 21, 2026.** Unforced Restart Manager exercised OS-generated application end-session handling. Full Windows sign-out/shutdown remains **pending**; no whole-session action was performed. This is a clean, idle synthetic-archive qualification, not a measurement of the worst-case shutdown timeout or a test of the timeout branch.

## Candidate and preflight

- Artifact: `TeleVault-84-7085fd4-win-x64-development.zip`, received via Taildrop in Downloads. SHA-256 `b12fb489418466a83514b95beb03a430c398c5beed4b260d799cf18bc4e04d3a`.
- Commit: `7085fd4357689be8698b35925652d86dd29c78d5`. Extracted `TeleVault.dll` ProductVersion: `1.0.0+7085fd4357689be8698b35925652d86dd29c78d5`.
- Host: Windows 11 Pro 25H2, build `26200.9974` x64, OPERON-BENCH. Active physical-console session ID `1`, `WTSActive`, unlocked by WTSInfoEx, current input and calling-thread desktop `WinSta0\Default`, unelevated. Provisioned .NET SDK `11.0.100` `win-x64`; candidate bootstrap CoreCLR was loaded from this provisioning. Local profile volume: NTFS.
- Before each candidate launch: checked the interactive bench, SDK architecture/version, no resident TeleVault, NTFS profile volume, ZIP digest, DLL ProductVersion, and extracted EXE/DLL digests. Rechecked interactive state and exact candidate identity before Restart Manager. Native UI Automation and candidate-owned window capture were used; no computer-use plugin was available to the runner.
- Each test used a fresh independent profile and freshly extracted verified candidate. Bootstrapped the archive, exited via tray, seeded two fake offline `chat_source` rows with no connector credentials, and launched the test instance. No real browser, Telegram, credentials, other archives or candidate processes, or GitHub writes. Previous #84 evidence was not modified.

## Restart Manager results

| Case | Candidate PID | Exact start FILETIME registered and returned | RM app type | `RmShutdown` duration (ms) | RM call to process exit (ms) | Exit code |
| --- | ---: | ---: | --- | ---: | ---: | ---: |
| Running, visible | 5176 | 134397326818893091 | `1` `RmMainWindow` | 45.5501 | 36.9377 | 0 |
| Running, hidden by ordinary Close | 10220 | 134397326954024159 | `2` `RmOtherWindow` | 32.0915 | 24.3758 | 0 |
| Stopped via confirmed Stop | 8620 | 134397327596285953 | `1` `RmMainWindow` | 44.7457 | 37.4060 | 0 |
| Native Stop confirmation open | 9492 | 134397327150062791 | `1` `RmMainWindow` | 48.2968 | 39.0087 | 0 |

For each test, a new `RmStartSession` succeeded; `RmRegisterResources` received exactly one `RM_UNIQUE_PROCESS` from the verified app process handle (`GetProcessTimes`), zero filenames and zero services. `RmGetList` returned exactly one matching PID, exact creation FILETIME, and console session `1`; reboot reason was `0` in all cases. `RmStartSession`, `RmRegisterResources`, `RmGetList`, `RmShutdown`, and `RmEndSession` each returned `0` in all four cases. `RmShutdown` used flags `0` (no force); `RmEndSession` ran in a finally block. No fallback simulated end-session messages, elevation, process killing, reboot, restart, or system/session shutdown calls were used. API duration is monotonic `Stopwatch`; process exit elapsed is precise pre-call system FILETIME to kernel-reported exit FILETIME. The process handle signaled with wait return `0` in every case. No separate window-message trace was installed.

## Window, worker, and recovery evidence

| Case | Native pre-RM state | Synthetic source IDs |
| --- | --- | --- |
| Running visible | Original candidate HWND was visible, enabled, and foreground; running label and Stop button | 84000101, 84000102 |
| Running hidden | Original candidate HWND still belonged to the live process but was invisible, non-iconic, after the ordinary Close system command | 84000111, 84000112 |
| Confirmed Stop | Clicked OK in the native confirmation; stopped label and Start button; main HWND visible and enabled with no modal | 84000121, 84000122 |
| Stop confirmation open | Candidate-owned foreground native `#32770` Stop dialog; its main HWND was disabled. No OK or Cancel was clicked before RM | 84000131, 84000132 |

- Immediately before RM, each running case had present DB/WAL/SHM, `writer.lock`, and `profile.lock`, all refusing a read-only exclusive open with Windows sharing violation `32`. Confirmed Stop already had no WAL/SHM and the database and both locks were free, while the app process remained alive.
- After RM all four cases had no WAL/SHM, and the database, writer lock, and profile lock could all be opened exclusively. On same-profile relaunch the worker was running with WAL and locks active again. Final tray **Exit TeleVault** returned process code `0` in all four cases and again removed WAL/SHM and released all locks. No TeleVault process remained.
- For each case, the same archive locator and store ID, both exact source IDs, and the synthetic payload SHA-256 matched the seeded baseline immediately after RM exit, during the same-archive relaunch, and after final tray Exit. SQLite `integrity_check` returned `ok` and `foreign_key_check` returned zero rows at all four checkpoints, including baseline.
- An earlier stopped setup attempt expected the profile lock to remain held after Stop and did not reach any RM call. The accepted Stop run used a fresh profile and records the observed released profile lock separately.

## Per-launch preflight timestamps (UTC)

All entries below matched the host/session/SDK, NTFS, ZIP SHA-256, and DLL ProductVersion listed above immediately before launch. Each cell gives time and resulting PID on 2026-11-21.

| Case | Bootstrap | RM test instance | Same-archive relaunch |
| --- | --- | --- | --- |
| Running visible | 11:04:40.4944557Z / 4784 | 11:04:41.8869203Z / 5176 | 11:04:42.5185282Z / 1132 |
| Running hidden | 11:04:54.2761657Z / 6780 | 11:04:55.3986174Z / 10220 | 11:04:55.9345736Z / 3804 |
| Confirmed Stop | 11:05:58.5290589Z / 8836 | 11:05:59.6255975Z / 8620 | 11:06:00.4055578Z / 4372 |
| Stop confirmation open | 11:05:13.8500699Z / 4508 | 11:05:15.0016676Z / 9492 | 11:05:15.7469603Z / 1508 |

## Sanitized window-only captures

No desktop, taskbar, other app, or archive path is visible in the deliverable captures. The two main-window images are limited to the worker status and control. No capture was taken for the hidden window; the report records the native HWND visibility and active WAL/locks instead.

| File | SHA-256 |
| --- | --- |
| `TeleVault-84-7085fd4-rm-running-visible.png` | `8f49348541030fc3d90710c52361c464dcab0606a6242fbb8578d3576ceae12d` |
| `TeleVault-84-7085fd4-rm-stopped.png` | `e182d25f513fd6c8f79e577740c96543a3f84bb880b7311f7492fe363bd8d6ad` |
| `TeleVault-84-7085fd4-rm-stop-confirmation.png` | `5cb63a69470cc742ff10105fb1c081746c6a81b691d7730d0d3c2c140723e9ae` |
