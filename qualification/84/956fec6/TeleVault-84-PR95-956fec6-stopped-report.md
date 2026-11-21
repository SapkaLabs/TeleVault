# TeleVault #84 / PR #95 stopped-resident handoff

**Ready for graceful shutdown by PCMAIN.** OPERON-BENCH retained one stopped TeleVault resident. No shutdown, reboot or sign-out was performed during staging.

| Evidence | Result |
| --- | --- |
| Bench | Ethernet `00-15-5D-E8-76-5A`. Windows 11 Pro 25H2 x64 build `26200.9974`. Windows boot `2026-11-21T16:29:47.7567030Z`. Active, unlocked RDP session `1`, matching the shell and input desktop `WinSta0\Default`. |
| Both launch gates | Isolated .NET SDK `11.0.100` `win-x64`. Delivered and private `TeleVault-84-956fec6-win-x64-development.zip` SHA-256 `d30fe60824f7095999437bb405d69e7026aafc90625f24604649a032fa480dea`. Both TeleVault DLLs reported ProductVersion `1.0.0+956fec6de619f92464e9bdd4e0b215333fc2499c`. Executable and DLL hashes also matched the candidate pins. |
| Offline restore | Exit `0`, then zero TeleVault processes before the GUI launch. Owner-only fresh profile and disposable qualified Rust fixture. Source and disposable seed inventories still matched the pinned manifest. |
| Native running | PID `3016`, created `2026-11-21T19:35:43.9697464Z` (UTC FILETIME `134397633439697464`), HWND `0x6039E`. Stop and Open browser enabled. One worker port on IPv4 and IPv6 loopback. Worker held the profile, writer and SQLite files. |
| Confirmed Stop | Accepted the same-PID native modal at HWND `0x60392`. The original main HWND stayed visible and enabled. Status `Archive worker stopped`, Start enabled, Open browser disabled. One Explorer tray icon. Windows and native TCP tables both showed zero listeners. Exclusive-open and byte-range probes showed the locks released. SQLite `-wal`, `-shm`, and rollback journal were absent. |
| Offline storage | Snapshot `2026-11-21T19:35:46.0342899Z`, independently repeated at `2026-11-21T19:36:39.8808368Z`. Immutable private SQLite copy returned `integrity_check=ok` and zero foreign-key violations. `wal_checkpoint(TRUNCATE)` on a separate private copy returned `busy=0`, `log=0`, `checkpointed=0` with identical DB bytes. Locator resolved to the restored archive with matching store and media markers. DB, locator, original and restore receipt matched the prelaunch baseline. |

| SHA-256 | Value |
| --- | --- |
| Locator | `d45db97f41799ab486784278c0bbd0b46de27a48cacce52a98f9c9718880d8ff` |
| Committed SQLite database | `e21a2189fe0bbec5408ebf51e86da4825cc37bac0fd88de9f080cf5b0a6373a0` |
| Rust fixture logical SQLite digest | `b1ed6f79195e23df4560270a446677f91c050780fbbb74e4137b9de83072244b` |
| Sole 52-byte original | `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e` |
| Store and media markers, each | `49e9ee0c765b141c36fa17846675c41e342399b5378de6f3fe3a1f14badc71e9` |
| Restore receipt | `838d4791d18aecc21120cebe1f1dc9438204fba6244a1ac29390ed13e821ab13` |

After power-on, confirm a later Windows boot and an active, unlocked bench session. Run `Stage-Stopped.ps1 -Step Postboot` from the protected case's `tools` directory before launching TeleVault. It checks for zero TeleVault processes and tray icons, compares storage hashes and lock state, and runs integrity checks on a new private copy. For an intentional recovery launch, check the candidate pins immediately beforehand, use the same synthetic profile, verify a new single owner with one tray icon and one loopback worker port, then use confirmed Stop and ordinary tray Exit. Compare the locator, immutable database and original again after exit. The local `HANDOFF.md` records exact paths and commands.

The initial baseline gate rejected the expected restore receipt. Its verified SHA-256 is now part of the baseline, and staging resumed from the completed offline restore. The tray recheck used two successive observations to let Explorer populate the overflow. The default Edge associations and two existing visible Edge window identities were preserved. No browser tabs or real Telegram data were inspected. The supplied crop was inspected on OPERON-BENCH and contains only TeleVault's synthetic stopped status and controls.
