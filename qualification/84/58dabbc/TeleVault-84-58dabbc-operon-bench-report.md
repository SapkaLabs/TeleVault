# TeleVault #84 Windows requalification

**The original native tray double-click foreground check remains pending.** On its first attempt, the gesture restored the original window on-screen and cleared its minimized state. The window was still in the background at the end of the three-second observation. Native tray single-click, tray-menu Open TeleVault, and same-profile relaunch each restored the original window to the foreground on the first attempt. Close, Cancel Stop, confirmed Stop, and Start passed.

## Candidate and bench

- Archive `TeleVault-84-58dabbc-win-x64-development.zip`
- ZIP SHA-256 `912bc4ae424a819fc30f47ddd56aecc0ae10042cd843a54533915bda2e979737`
- Source revision `58dabbcd0eb08241b4834273319059a30fb3b3ac`
- `TeleVault.dll` ProductVersion `1.0.0+58dabbcd0eb08241b4834273319059a30fb3b3ac`
- Linked OPERON-BENCH, Windows 11 Pro 25H2 x64, build `26200.9974`. Active console session `1`, WTSActive, unlocked input desktop `WinSta0\Default`. Harness and app ran non-elevated on fixed local C: NTFS.
- The provisioned local x64 SDK was `.NET 11.0.100`. The owner loaded CoreCLR from its Microsoft.NETCore.App `11.0.0` runtime.
- Immediately before each candidate invocation, the harness checked the hostname, Windows build and architecture, session and input desktop, ZIP SHA-256, DLL ProductVersion, and all 23 extracted files against hashes of the ZIP entries. The verified checkpoints in the clean run were 12:16:35.598 and 12:16:42.039 local time on 2026-11-21.
- The synthetic `--profile` directory was absent at launch. The candidate created its archive and locator inside that profile. Native Windows UI Automation, mouse input, Win32 window state, and process-owned PrintWindow captures were used because the computer-use skill and plugin were unavailable. The run used a synthetic archive and involved no real account, browser launch, restart, sign-out, elevation, code edit, or GitHub write.

## Clean run results

All checks used original PID `4840` and HWND `1442030`. The owner was the sole resident candidate after every activation. Each Minimize check began with a separate standard native Minimize. Each began hidden and iconic with its window origin at (-32000, -32000) and its original SQLite WAL open. Timings are elapsed to the first matching poll from the start of each action.

| Check | Result | Observation |
| --- | --- | --- |
| Fresh worker | Pass | The original window showed **Archive worker running** and enabled **Stop**. The SQLite WAL was open. The database and store marker matched the locator. |
| First native tray double-click after Minimize | Pending | The original HWND was first sampled on-screen and non-iconic at 191 ms, with bounds (244, 221)–(780, 498). At 3,014 ms the app was still visible and non-iconic, while foreground HWND `721906` was the same as before activation. The sole original owner and WAL stayed active. This reproduced the focus issue on two fresh-profile owners, PIDs `4948` and `4840`. |
| First tray context menu **Open TeleVault** after Minimize | Pass | The original window was visible, non-iconic, on-screen and foreground at 268 ms. WAL stayed open. |
| First same-profile relaunch after Minimize | Pass | Client PID `10460` exited 0. The original window was visible, non-iconic, on-screen and foreground at 105 ms. WAL stayed open. |
| First native tray single-click after a separate Minimize | Pass | One physical click restored the original window, visible and non-iconic on-screen and foreground at the 1.2-second observation after clicking. WAL stayed open. |
| Close and restore | Pass | Native Close hid the original owner with its WAL open. The first tray context menu **Open TeleVault** restored it to the foreground at 265 ms. |
| Cancel Stop | Pass | The foreground native confirmation was owned by the original window and disabled it. **Cancel** returned focus to the original window with the worker running, WAL open, and the original archive still selected. |
| Confirmed Stop | Pass | A second owned, foreground confirmation disabled the original window. **OK** returned focus to the original window. Settings still showed the selected archive, with **Archive worker stopped**, **Start** enabled, and the WAL closed. |
| Start | Pass | The original window showed **Archive worker running** with **Stop** enabled and reopened the WAL on the same archive. The locator digest, store marker, and Settings selection matched through Cancel, Stop and Start. |
| Tray Exit | Pass | The original owner exited 0, no candidate processes remained, and the WAL was closed. |

The prior b202cdf double-click left the window iconic and off-screen. This candidate cleared both conditions on its first double-click. The remaining pending result is foreground focus after that original gesture. The PNG for the double-click shows the inactive title bar. The foreground check comes from Win32 window state.

The first bench attempt used a foreground requirement before Minimize and a synchronous UI Automation Stop action that timed out while the native modal was open. The clean run used a verified physical title-bar click before testing and physical clicks for Stop, Cancel, OK, and Start. The title-bar click after the pending double-click result occurred after that result was recorded, before the next independent test. The prior b202cdf evidence directory was preserved.

## Inspected window captures

Each PNG was opened on OPERON-BENCH and checked for readability and privacy. They contain only the TeleVault window or its native Stop dialog. The archive path is synthetic. Several steps produced identical window pixels. Their event, owner and timing checks were recorded independently.

| File | SHA-256 |
| --- | --- |
| `TeleVault-84-58dabbc-initial-running.png` | `e238cbcd553899419e2aa67079c1a4f3db75cfb887576b3e2b74de0855a50844` |
| `TeleVault-84-58dabbc-minimize-native-tray-visible.png` | `3c43343c7129585016b3a2e34cb13d5489856509e9926c23f7335e21fd5fe7cb` |
| `TeleVault-84-58dabbc-minimize-tray-open.png` | `7629e70f178f8f6a0e19d4c38e6923b6924236cbbf12e94f7aa967b6efb615d3` |
| `TeleVault-84-58dabbc-minimize-same-profile-relaunch.png` | `7629e70f178f8f6a0e19d4c38e6923b6924236cbbf12e94f7aa967b6efb615d3` |
| `TeleVault-84-58dabbc-close-tray-open.png` | `7629e70f178f8f6a0e19d4c38e6923b6924236cbbf12e94f7aa967b6efb615d3` |
| `TeleVault-84-58dabbc-stop-confirmation.png` | `5cb63a69470cc742ff10105fb1c081746c6a81b691d7730d0d3c2c140723e9ae` |
| `TeleVault-84-58dabbc-cancel-stop-running.png` | `55c74a78237e6cc062f063904ddb5b27a1f38d863ba42a349dadef943c151ace` |
| `TeleVault-84-58dabbc-confirmed-stopped.png` | `3cab918a45f79dc44d3de4720ed4ba6e785af58c46be331ec2ecf624d0ac890f` |
| `TeleVault-84-58dabbc-started-original-archive.png` | `7629e70f178f8f6a0e19d4c38e6923b6924236cbbf12e94f7aa967b6efb615d3` |
