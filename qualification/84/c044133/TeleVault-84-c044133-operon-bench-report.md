# TeleVault #84 focused Windows regression

**PASS.** On OPERON-BENCH, the first valid native tray double-click after Minimize restored the original owner window and gave it foreground focus. The original PID was 7568 and original HWND was 1049374. At the first restored sample, 121 ms after the gesture began, the window was visible, non-iconic and on-screen, and the Win32 foreground HWND was 1049374. It retained all of those states through the 3,076 ms sample with no further input or focus assistance. The original worker remained running.

## Candidate and environment

- Candidate ZIP in Downloads was `TeleVault-84-c044133-win-x64-development.zip`.
- ZIP SHA-256 was `fa5012ec0d248bc955afde42970a21d8442a88e0d3aaee66bcb8501fef948cc6`.
- Candidate commit was `c044133616b45256c12f941fa217d24194acd26f`. The extracted `TeleVault.dll` ProductVersion was `1.0.0+c044133616b45256c12f941fa217d24194acd26f`.
- Both clean-run invocations verified OPERON-BENCH, Windows 11 Pro 25H2 x64 build `26200.9974`, active console session 1 (`WTSActive`), unlocked input and thread desktops `WinSta0Default`, non-elevated execution, the same persistent isolated x64 .NET SDK `11.0.100`, ZIP SHA-256, DLL ProductVersion and all 23 extracted file hashes against ZIP contents. Prelaunch records were 12:23:34.453 and 12:23:50.611 local time (UTC+02:00) on 2026-11-21. The owner loaded CoreCLR 11.0.0 from that SDK.
- The owner started with a fresh synthetic profile directory on fixed local NTFS that was absent at launch. It created the archive inside that profile and showed **Archive worker running** with an open SQLite WAL. Each activation began with a separate native system Minimize command.

## Tray and singleton checks

Immediately before the first tray double-click, the sole owner was hidden, iconic, off-screen and enabled with its WAL open. The window bounds were (-32000, -32000) to (-31840, -31972) and foreground HWND was 721906. These values, the previous foreground HWND, and the initial restored bounds matched the previous clean run. The mouse stayed on the same validated shell hit target for two native click pairs spaced 96.3 ms apart, within the 500 ms Windows double-click threshold.

| First activation after Minimize | Result | Observed window state |
| --- | --- | --- |
| Native tray double-click | Pass | Original HWND/PID was visible, restored, on-screen and foreground by the 121 ms sample, and still foreground at 3,076 ms. Restored bounds were (244, 221) to (780, 498). |
| Native tray single-click | Pass | Original HWND/PID was visible, restored, on-screen and foreground at the 16 ms first sample and 1,214 ms final sample. |
| Tray menu **Open TeleVault** | Pass | Original HWND/PID was visible, restored, on-screen and foreground at the 269 ms sample measured from tray-menu activation start. |
| Same-profile relaunch | Pass | Client PID 5016 exited 0. The original HWND/PID was visible, restored, on-screen and foreground at the 189 ms sample measured from the start of the relaunch check, including preflight. |

All four checks kept the original archive selection and open WAL. Native tray Exit then returned exit code 0, left zero candidate processes and closed the WAL.

The preliminary harness used an invalid PowerShell point constructor and stopped before issuing either left-click gesture. The clean rerun corrected the constructor and used a separate absent-at-launch profile. Earlier evidence was preserved. The test ran without sign-out, restart, a browser, live Telegram, credential access or elevation.

## Evidence

`TeleVault-84-c044133-first-native-double-click.png` is the 536 × 277 original-window-only capture taken immediately after the double-click observation. The crop was opened and inspected on OPERON-BENCH. The title and worker status are readable. The visible path fragment belongs to the synthetic archive. The foreground result comes from the sampled Win32 foreground HWND.

PNG SHA-256 `b60ff6f0164acb147d8a078d93b50470be93bb71e63df0c7803c05370f9131f6`.

