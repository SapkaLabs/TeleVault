# TeleVault #84 native Windows qualification

**Qualification failed the first-activation restore check.** After ordinary Minimize hides TeleVault to the tray, the first tray **Open TeleVault** or same-profile relaunch leaves the owner minimized and off-screen. A second activation restores it. The worker stays active and the owner PID and HWND stay the same.

## Candidate and environment

- Candidate ZIP: TeleVault-84-b202cdf-win-x64-development.zip
- ZIP SHA-256: f27fee1376a3ff3feec631b4c470d76090f31291e9bc49c052bba038a20d8fcc
- Source revision: b202cdfa2e3cf680c394d7332b974de33604a967
- Desktop DLL ProductVersion: 1.0.0+b202cdfa2e3cf680c394d7332b974de33604a967
- T3 linked environment OPERON-BENCH ran Windows 11 Pro 25H2 x64, build 26200.9974. The test harness and app ran non-elevated in active, unlocked console session 1 on input desktop WinSta0\Default, on fixed local C: NTFS.
- The suite and all 17 candidate launches independently verified the bench, x64 OS, active session and input desktop, ZIP SHA-256, Desktop DLL ProductVersion, and the extracted files against the extraction manifest. The process-local DOTNET_ROOT_X64 selected the x64 SDK 11.0.100. The owner loaded CoreCLR 11.0.0 from that SDK.
- The bench had no computer-use skill or plugin. Testing used native Windows UI Automation, mouse input, Win32 window state and process-owned PrintWindow captures. The app, profile and archive locations were disposable. No credentials, Telegram access, existing archive or profile, browser, elevation, OS shutdown, sign-out, or GitHub writes were involved.

## Results

| Check | Observation |
| --- | --- |
| Fresh profile and concurrent startup | Two normal invocations used the same absolute --profile. The directory did not exist before launch. PID 9420 / HWND 656158 became the sole visible owner and showed **Archive worker running**. The archive and locator were created inside the synthetic profile, with an active SQLite WAL. PID 10604 exited 0. Launch checkpoints were approximately 52 ms apart. |
| Maximize, Close and Minimize | Maximize style was absent and the native system-menu item was disabled. Ordinary Close hid the window and kept the original worker and WAL active. The first tray Open after Close restored the same HWND/PID. Ordinary Minimize hid the window and left the owner iconic with the WAL active. |
| First tray restore after Minimize | **Failed.** The first tray Open left HWND 656158 / PID 9420 visible by the Win32 flag but still iconic, with off-screen bounds at (-32000, -32000). The second tray Open restored it. Double-click on the tray icon as the first activation also left it iconic. A subsequent tray Open restored it. |
| First relaunch after Minimize | **Failed to restore the window.** With no tray action after Minimize, PID 7844 exited 0 but HWND 852880 / PID 10840 was still iconic after 1.3 s. PID 3684 exited 0 and restored that same owner on the second activation. The WAL stayed active. |
| Repeated singleton activation after Close | Three same-profile relaunches after Close restored the same owner to the foreground. Client PIDs 3268, 10960 and 5284 each exited 0. One owner and the original WAL remained active. |
| Cancel Stop, Stop, Start | The native confirmation owned focus and disabled the widget. Cancel kept the worker running and the original folder selected. Confirmed Stop closed the WAL, left the same Settings and folder visible, and enabled Start. Start reopened the same archive on HWND 656158 / PID 9420. |
| Cancel folder chooser | The locator SHA-256 stayed identical, the proposed destination remained absent, and the worker and source WAL stayed active. |
| Confirm move while running | The selected parent produced the child folder TeleVault Archive. The native confirmation and then the **Moving archive** modal owned focus with the main window disabled. UI Automation observed **Copying archive files…**. By the next sample focus had returned to HWND 656158, which showed **Archive moved. Press Start to resume.** A readable progress PNG could not be captured before the modal closed. |
| Move result and Start | The locator and Settings both selected the new child folder. The worker stayed stopped with Start enabled and no active WAL. The source remained, and its SQLite file, store ID and media ID matched the destination before Start. Start reopened the destination in the same window and profile. The new WAL was present and the source WAL was absent. |
| Offline CLI move and reopen | With zero resident TeleVault processes, --profile followed by --move-archive to the second disposable destination exited 0 (PID 12272). The locator selected that destination. The prior copies remained and the copied SQLite file and IDs matched. A new launch, PID 11512 / HWND 132126, showed the CLI destination and ran its worker. |
| Tray Exit | The successful fresh owner (9420), post-CLI owner (11512) and direct Minimize follow-up owner (10840) each exited 0 by the native tray command. Final resident process count was zero and the selected archive WAL was closed. |

## Startup setup finding

An earlier harness attempt hit PowerShell argument validation before starting a process. After correcting that harness, an explicitly pre-created empty profile produced **Archive worker could not start** and **Archive folder unavailable**, both with the optional empty --archive-folder and when only --profile was passed. Both attempts showed one TeleVault window and wrote no locator or archive. The optional-folder attempt tracked PID 11080 / HWND 525310 and client PID 3788. That harness did not retain reliable exit codes for those two processes. The profile-only retry tracked PID 8624 / HWND 459744 and client PID 11600. Both exited 0, including the owner via tray Exit. The empty harness directory was verified empty and set aside. The same absolute profile path then passed startup when absent at launch.

## Evidence

Each PNG was inspected on OPERON-BENCH for readability and privacy. Captures contain only the candidate window or its dialog and synthetic paths where applicable.

| File | SHA-256 |
| --- | --- |
| TeleVault-84-b202cdf-startup-refusal.png | d6ee8291eedcf2e8981dfc0001c4777d561d2e186444d0b264d78002a039c23b |
| TeleVault-84-b202cdf-stopped-settings.png | 60b6c1e7304e2697e0dbd8829da3a571e63b467a671e8243eebf6eabee0106cc |
| TeleVault-84-b202cdf-move-confirmation.png | d2b7206badb59687c9e03b0ab7cbff0d616535816bf902b51f670e10c806d09d |
| TeleVault-84-b202cdf-moved-stopped.png | 23f18986d1660b7ef5954e9113cd1223a142ed18d2b05b4e0b9fe5d8655ea771 |
| TeleVault-84-b202cdf-cli-reopened.png | aea66fe1dcfc269f6d3d777c099cba00bf6e7505d92729ff0654483654914791 |

## Pending separate runs

- Real OS shutdown or sign-out.
- Authorized reader/reopen and browser tests tied to #83 and integration.
- Different Windows user, elevation and remote-session cases.
