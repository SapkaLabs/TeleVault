# TeleVault #86 Windows identity boundary attempt

The single UAC attempt was canceled. The elevated driver did not start, so the two local identity checks and the optional remote comparator remain untested. The ordinary synthetic owner stayed stable through cancellation and then exited cleanly through its native tray command.

## Bench and build

- OPERON-BENCH, Ethernet MAC `00-15-5D-E8-76-5A`, Windows 11 Pro x64 build `26200.9974`.
- One authorized normal guest restart followed confirmation that the stock Edge run released the bench. The physical console and T3 shell then matched in active, unlocked session 1, with the owner’s Limited token (type 3, elevation false and administrator group disabled).
- The pinned candidate ZIP and installed executable and DLLs passed staged preflight before launching the ordinary owner and before invoking RunAs. Isolated win-x64 SDK `11.0.100` and `Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App` and `Microsoft.AspNetCore.App` frameworks `11.0.0` passed the same checks.

| Artifact | Verified value |
| --- | --- |
| Ordered reviewed script-set SHA-256 | `5e08faabbd9ddc6b8df186591ca4e365c9587be10e8ddb56936a716f395ecff1` |
| TeleVault-85-bff393c-win-x64-development.zip SHA-256 | `406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f` |
| TeleVault.exe SHA-256 | `9262eaa99430515dd1b67a012df92a9b09ba2c84a25869a85ec3463e98e7cac3` |
| TeleVault.dll SHA-256 | `ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e` |
| TeleVault.Worker.dll SHA-256 | `4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9` |
| ProductVersion | `1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769` |

## Observed outcome

- At 2026-11-21 23:10 UTC, the ordinary Limited owner started in a fresh owner-only NTFS directory with a synthetic archive. The baseline recorded PID 1084, HWND 262700 and listeners `::1/62652` and `127.0.0.1/62652`.
- Readiness was sent before the parent’s explicit prompt release. The staged one-use gate recorded 23:11:08 UTC. Windows consent was observed in session 1. The RunAs command ended with PowerShell exit code 1 and the exact text “The operation was canceled by the user.” This error alone cannot distinguish dismissal from a timeout. The gate remained consumed.
- The elevated driver marker, result file and alternate profile were absent after cancellation. There was no same-owner Full-token launch or distinct standard-user launch, so no app or access-denial codes were measured for either case. Account and profile inventories found zero entries matching the disposable-run pattern. The consent process was gone.
- The owner’s PID, start time, HWND, loopback endpoints and database ownership and ACL protection flag matched the baseline after cancellation. By the cleanup preflight, T3 was in active, unlocked session 1 and the physical console was locked in session 3. The Windows session reconnect was logged at 23:14:30 UTC, after cancellation was already observed.
- At 23:17:05 UTC, the verified synthetic owner’s native tray Exit returned 0. Zero TeleVault residents and zero original listeners remained, and the activation pipe was gone. The writer lock changed from held to free. The database and profile lock could be opened exclusively without reading contents. The synthetic profile, staged scripts and earlier evidence were preserved.
- The optional remote companion ZIP, probe DLL and PCMAIN public key matched their reviewed pins. The prompt ended before account creation, so there was no disposable identity for the authenticated comparator. No remote probe or credential envelope was created.

## Remote companion pins

- Companion ZIP SHA-256 `4b6bd36398d65d5764eff09017c486bb99b822306f14375179dd9a2cfdb20037`
- Probe DLL SHA-256 `c4108ea3bd362dc43e3b6b044610655e55dd17cde5614db4e25173f5b7562156`
- PCMAIN public key SHA-256 `71197fc80a674220600af9f0e764982414747cb527bc88c400b39952d4abb1f9`
