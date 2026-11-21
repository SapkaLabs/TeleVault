# TeleVault #85 / draft PR #98 — bff393c native qualification

**Result:** Native controls, independent cold missing-archive startup, and isolated controlled FATAL passed for source `bff393c82f305c14a7bd3d424975c0a6adaa4769`. Run: November 22, 2026 bench local time (November 21, 2026 UTC). The superseded `0a53b11` packages were hash-checked only; no window or CLI test was launched from them.

## Identity and scope

- OPERON-BENCH; active Ethernet MAC `00-15-5D-E8-76-5A`; Windows 11 Pro x64 `26200.9974`. Before each candidate dispatch: validated the unlocked active interactive console, expected resident count, NTFS, candidate ZIP hash, both app DLL hashes and ProductVersion, and isolated x64 SDK `11.0.100` with `Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App`, and `Microsoft.AspNetCore.App` all x64 `11.0.0`. FATAL preflight also validated its ZIP and harness DLL, and both extracted app DLLs matched the native package.
- The previous smoke's cleanup was confirmed before the first dispatch. The shared app diagnostic folder was absent initially. Tests used fresh synthetic profiles and archives in owner-only NTFS scratch. Only exact-build app logs from this synthetic run were read. No live Telegram, code-host writes, reboot, handler changes, private browser content reads, browser input, or process termination by the tester.

| Artifact | SHA-256 |
| --- | --- |
| `TeleVault-85-bff393c-win-x64-development.zip` | `406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f` |
| `TeleVault-85-bff393c-controlled-fatal.zip` | `cc8064e3dae813233950d7557e0790fa2e5fb6019aec91bfba6a730014fb8c38` |
| `TeleVault.dll` (both ZIPs) | `ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e` |
| `TeleVault.Worker.dll` (both ZIPs) | `4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9` |
| `TeleVault.DiagnosticIntegrationProbe.dll` (FATAL ZIP) | `c96210f6edf44c5ed12f68cd98ea88ff49f5b31efafcf56994d39cef987ce340` |

Both app DLLs' ProductVersion: `1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769`.

## Native observations

- **Offline CLI:** Original read `TRACE`; set and reread `DEBUG`; invalid value exited `2` with usage on stderr and empty stdout; reread showed invalid input did not alter `DEBUG`; set `TRACE`. Valid calls exited `0` with the expected stdout and empty stderr. Both streams were redirected; the process handles were retained for exit-code checks. No offline case created a profile/archive, left a listener, or left a resident.
- **Fresh startup and Settings:** One native resident opened a previously absent profile/archive, held writer, SQLite and profile locks, and listened only on loopback. Settings showed the exact diagnostics folder and “Diagnostics ready.” The inspected, candidate-owned crop shows `TRACE` and readiness; the path is masked. A separate noninteractive writer runner started after this app's zero-resident launch gate and confirmed it finished before native controls continued.
- **Live and stopped controls:** GUI `DEBUG` was read back by the resident CLI; CLI `WARN` appeared in Settings; CLI returned it to `TRACE`. Native Stop disabled Open browser, released archive writer/SQLite holds, and removed the listener. Both GUI and CLI level changes left it stopped. Explicit Start in the original resident reacquired locks and brought back a loopback listener under a distinct `serviceRun`; each run correlated through starting/started/stopping/stopped.
- **Cross-profile TRACE:** A read-only CLI control left the resident minimized; ordinary activation restored and foregrounded the same HWND. Distinct client request IDs paired `ControlSent`/`ControlAccepted` and `ActivationSent`/`ActivationAccepted`, with `Complete` and the same original resident launch ID. Primary profile/archive file hashes and lock state were unchanged; alternate profile/archive stayed absent. Existing Edge window and tab identifiers and selection state were unchanged across the requests. Normal startup and relaunch logged synthetic `BrowserOpened` events; the tester did not navigate or close browser tabs.
- **Exit and persistence:** Tray Exit returned `0`, reclaimed writer, SQLite and profile locks, left no WAL/SHM, and ended the desktop resident. `DEBUG` survived Exit, an offline read and native relaunch. The initial effective level `TRACE` was restored and confirmed through offline CLI. The app logs were retained.
- **Independent cold missing archive:** A fresh profile referenced an absent synthetic archive. Native startup gated Open browser, created no archive and no listener, and left Edge's structure unchanged. There was one safe `ERROR WorkerStartFailed` with `Unavailable`, no successful worker start for that launch, and normal `LaunchExited` after tray Exit. All nonempty app logs from before this launch were still available byte-for-byte afterward, including rotated files. Audit parsed 42 exact-build JSONL records with UTC timestamps and no detected raw path/URL markers or FATAL.

## Controlled FATAL

Reviewed embedded `ControlledFatalProbe-source.txt`. The harness uses the shipped `MainWindow` and `DiagnosticLog`, substitutes a synthetic `IHostedService`, and throws a deterministic `IOException` in Stop. With a fresh nonexistent absolute NTFS scratch path and no other TeleVault/probe resident at preflight, the harness's real form was independently observed as the only candidate window and closed itself without input. Process exit was `0`, stderr was empty, and no process remained. The isolated log held exactly one JSONL record: `FATAL UnsafeWriterState` with a nonempty worker run ID, no exception canary, and no other severity. Its final bounded drain took **33 ms** against a **1 s** limit. Production log bytes and Edge tab structure did not change.

No requested case for `bff393c` was blocked. Raw logs, clipboard data, profile paths, run identifiers and browser content were not included in these artifacts.
