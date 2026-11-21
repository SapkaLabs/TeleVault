# TeleVault #84 / PR #95 confirmation shutdown recovery

**PASS on OPERON-BENCH, 2026-11-21.** The native Stop confirmation was pending before PCMAIN's ordinary Hyper-V guest shutdown. After a separate power-on, the original synthetic profile auto-started the same archive worker. Native tray **Exit TeleVault** then returned the profile and archive to the verified offline baseline.

## Shutdown and startup evidence

The final pre-shutdown marker at `19:49:32.6623833Z` records owner PID `6968`, creation UTC FILETIME `134397640699519473`, session `2`, and a visible disabled parent `0x40310`. Foreground modal `0x30032`, **Stop the TeleVault service?**, was visible, enabled and owned by the parent. The marker records the native OK and Cancel controls and leaves the modal unanswered. That owner held the profile and writer byte-zero locks, SQLite handles, one Explorer tray icon and both loopback listeners on port `55390`.

| UTC | Source | Observation |
| --- | --- | --- |
| `19:52:36.2575693Z` | Supplied PCMAIN record | Ordinary `Stop-VM` requested |
| `19:52:36.3006503Z` | User32 1074, record 2128 | Other (Planned), shutdown |
| `19:52:37.6750203Z` | LocalSessionManager 23, record 184 | Session `2` logoff succeeded |
| `19:52:40.0388528Z` | EventLog 6006, record 2131 | Event Log stopped |
| `19:52:42.6026357Z` | Kernel-General 13, record 2147 | OS shutdown |
| `19:52:43.8084244Z` | Supplied PCMAIN record | VM Off |
| `19:52:49.6047398Z` | Kernel-General 12, record 2148 | New OS startup event |
| `19:52:49.6049357Z` | Kernel-Boot 20, record 2151 | Previous shutdown and current boot both successful |
| `19:52:51.6834299Z` | Supplied PCMAIN record | VM Running after separate `Start-VM` |
| `19:52:52.5596820Z` | Win32_OperatingSystem | Current boot time. Previous boot was `19:39:41.1795210Z`. |
| `19:52:58.3787795Z` | LocalSessionManager 22, record 193 | Shell started in new console session `1` |

The guest window from the marker through startup contained zero Kernel-Power 41 and EventLog 6008 entries. The exit code for the pre-shutdown TeleVault owner was unobserved.

## Offline verification and same-profile relaunch

At `19:56:31.9523056Z`, the recorded owner, main HWND, modal, listener and tray icon were absent, with zero TeleVault processes. The profile and writer byte-zero locks and database file were free. WAL, SHM and rollback journal were absent. The private SQLite probe returned integrity `ok`, zero foreign-key violations and a checkpoint result of `busy=0, log=0, checkpointed=0`. The locator, store and media identity markers, committed database, logical SQLite data, sole retained original and restore receipt matched the staged baseline.

The launch gate verified OPERON-BENCH MAC `00-15-5D-E8-76-5A`, Windows 11 Pro 25H2 x64 build `26200.9974`, active unlocked console session `1` on `WinSta0\Default`, SDK `11.0.100 win-x64`, ZIP SHA-256 `d30fe60824f7095999437bb405d69e7026aafc90625f24604649a032fa480dea` and both DLL ProductVersions `1.0.0+956fec6de619f92464e9bdd4e0b215333fc2499c`.

At `19:56:34.7617296Z`, the normally relaunched owner PID `2876`, creation UTC FILETIME `134397645923339928`, showed **Archive worker running** for the same locator and store, held the profile and writer locks, and owned both loopback listeners on port `56160`. The live private SQLite snapshot matched the staged data and committed database. Native tray **Exit TeleVault** was requested at `19:56:36.1538005Z`. The test directly observed that relaunched PID exit with code `0` at `19:56:36.2826432Z`. At `19:56:37.4819459Z`, the final offline check reproduced the prelaunch results and matched the staged baseline again.

| Synthetic baseline | SHA-256 |
| --- | --- |
| Locator | `d45db97f41799ab486784278c0bbd0b46de27a48cacce52a98f9c9718880d8ff` |
| Committed SQLite | `e21a2189fe0bbec5408ebf51e86da4825cc37bac0fd88de9f080cf5b0a6373a0` |
| Logical SQLite | `b1ed6f79195e23df4560270a446677f91c050780fbbb74e4137b9de83072244b` |
| Sole retained original, 52 bytes | `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e` |
| Store and media identity markers, each | `49e9ee0c765b141c36fa17846675c41e342399b5378de6f3fe3a1f14badc71e9` |
| Restore receipt | `838d4791d18aecc21120cebe1f1dc9438204fba6244a1ac29390ed13e821ab13` |
