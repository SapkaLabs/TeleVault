# TeleVault #84 / PR #95 native Stop confirmation handoff

**Ready for PCMAIN's later clean shutdown.** The separate confirmation case is `TV84-Confirmation-956fec6-20261121T194435558Z`. Final verification at `2026-11-21T19:49:32.6623833Z` found the exact foreground modal open and unanswered. This task performed no shutdown, reboot or sign-out.

| Evidence | Observation |
| --- | --- |
| Offline before launch | `2026-11-21T19:47:48.8708282Z`. Zero TeleVault processes and tray icons. Prior test PID, HWND and port absent. Locks released, no sidecars, and original offline baseline matched. |
| Launch gate | `2026-11-21T19:47:49.9155297Z`. OPERON-BENCH Ethernet `00-15-5D-E8-76-5A`, Windows 11 Pro 25H2 x64 build `26200.9974`, active unlocked console session `2`, thread and input desktop `WinSta0\Default`. Isolated SDK `11.0.100 win-x64`. |
| Candidate | ZIP SHA-256 `d30fe60824f7095999437bb405d69e7026aafc90625f24604649a032fa480dea` for the private and delivered copies. The executable and both DLL hashes matched the candidate pins. Both DLL ProductVersions were `1.0.0+956fec6de619f92464e9bdd4e0b215333fc2499c`. |
| Worker | Normal launch against the original synthetic profile auto-started the same archive. PID `6968` created `2026-11-21T19:47:49.9519473Z`, UTC FILETIME `134397640699519473`, main HWND `0x40310`. |
| Native confirmation | Stop requested at `19:47:52.2532880Z`. Modal observed at `19:47:52.4825883Z`, first handoff verified at `19:47:54.5444929Z`. Dialog `0x30032`, native class `#32770`, title **Stop the TeleVault service?**, owned by main HWND `0x40310` in the same PID. Main window visible and disabled. The dialog was visible and enabled, then verified foreground with exact native `OK` HWND `0x30034` and `Cancel` HWND `0x3003A`. Neither button was used. |
| Live network and tray | Exactly one TeleVault process and one Explorer tray icon. That PID owned TCP `127.0.0.1:55390` and `[::1]:55390`, with zero UDP endpoints. |
| Live locks | Profile and writer held at byte zero. SQLite database, its 0-byte WAL, and its 32,768-byte SHM were held. Rollback journal absent. |
| Private snapshot | `2026-11-21T19:49:32.5422928Z`. SQLite integrity `ok` and zero foreign-key violations. Private `wal_checkpoint(TRUNCATE)` gave `busy=0, log=0, checkpointed=0` with matching committed bytes. Locator, store and media markers, sole synthetic original and restore receipt matched the stopped baseline below. |

| Baseline SHA-256 | Value |
| --- | --- |
| Locator | `d45db97f41799ab486784278c0bbd0b46de27a48cacce52a98f9c9718880d8ff` |
| Committed SQLite | `e21a2189fe0bbec5408ebf51e86da4825cc37bac0fd88de9f080cf5b0a6373a0` |
| Logical SQLite | `b1ed6f79195e23df4560270a446677f91c050780fbbb74e4137b9de83072244b` |
| Sole synthetic original, 52 bytes | `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e` |
| Store and media markers, each | `49e9ee0c765b141c36fa17846675c41e342399b5378de6f3fe3a1f14badc71e9` |
| Restore receipt | `838d4791d18aecc21120cebe1f1dc9438204fba6244a1ac29390ed13e821ab13` |

The pinned profile contained only its locator and lock. The default Edge HTTP/HTTPS route and two existing window identities were verified through staging. No browser or Telegram actions were performed. The supplied crops show the synthetic worker status during the first relaunch and the exact Stop confirmation during the second launch. Any outcome of PCMAIN's later shutdown is pending.
