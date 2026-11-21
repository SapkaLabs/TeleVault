# TeleVault #86 native and stock Edge parity

**Passed on OPERON-BENCH** on November 21, 2026 UTC, using the exact development candidate built from `bff393c82f305c14a7bd3d424975c0a6adaa4769`. The isolated suite confirmed process exit before the offline restore. The bench used Windows 11 Pro 25H2 x64 build `26200.9974`, Ethernet MAC `00-15-5D-E8-76-5A`, and the active unlocked WinSta0 Default interactive session. The preflight rechecked the bench, both ZIPs, the candidate executable and DLL fingerprints, and the x64 `DOTNET_ROOT_X64` SDK `11.0.100` with Core, Windows Desktop, and ASP.NET Core `11.0.0` before each launch. Both product DLLs reported `1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769`. The stock Edge build was `158.0.4370.33`.

| Check | Observed result |
| --- | --- |
| Offline `--restore-archive` | Exit 0 from a fresh owner-only fixed NTFS profile and destination. The full Rust source included a nonempty WAL and SHM, the empty `writer.lock`, and media directories. The restored locator selected the expected archive. Immutable SQLite integrity was `ok` with zero foreign-key violations. |
| Stock Edge archive and history | Native **Open browser** created an authorized stock Edge tab on the candidate-owned loopback listener. Browser Settings → Capture and storage matched the native Active archive folder and locator. Pine Demo Group showed the deleted message and retained `abc` and `abc123` revisions. |
| Scoped reader search | Pine **Search this chat** returned the Pine Pebble hit and an actionable deleted `abc` history result. Cedar and Foreign content was absent from the Pine results. Cedar Demo Group showed Cedar content only. Foreign was absent from the picker and both verified timelines. |
| Save original | The shipped browser action downloaded a new 52-byte file with SHA-256 `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e`. |
| Close and first native tray reopen | Caption Close hid the window and left the original worker reachable. The first native tray click restored the original window, resident, and listener. |
| Stop, Settings, Start, and browser reopen | Confirmed Stop removed the original listener, released the writer and SQLite holds, disabled Open browser, and enabled native Settings Change folder. Start brought up a distinct loopback listener in the same resident. Open browser created a fresh authorized stock Edge tab on that listener. |
| Same-profile and cross-profile launch | Both secondary clients exited 0. The original owner, window, listener, and locator stayed selected. The alternate profile and archive paths stayed absent. |
| Graceful tray Exit and retention | The native tray Exit command returned 0. The offline restored archive had no WAL or SHM sidecars, retained the same logical SQLite digest and verified original, and had no pending staging artifacts or retained archive/profile locks. The locator digest and complete source inventory, including the source WAL and SHM, matched their baselines. |

## Diagnostic health

The original level was `TRACE`. The native health counters already showed 1 write or settings error and 0 dropped records before the controlled fault. In the first second after the minute boundary, an owner-only NTFS `FileStream` byte-range lock covered the next append bytes of the active log. One read-only protected CLI control still returned `TRACE`, while native Settings showed degraded health with 7 write or settings errors and 2 dropped records. After unlock, the next benign protected CLI control wrote an exact-build `ControlAccepted` event from the same resident launch. The worker stayed usable, and the original `TRACE` value was retained. The diagnostic crop shows the visible count of 7. The dropped-record count was read from the control value.

## Evidence

Seven crops were visually inspected. They show the masked browser storage path, native running and stopped controls, the Pine archive and retained history, the stopped Change folder control, and the diagnostic health field. `fingerprints.csv` records the pinned inputs, candidate binaries, and synthetic integrity fingerprints. `SHA256SUMS.txt` covers the evidence files. The restored SQLite logical digest was `b1ed6f79195e23df4560270a446677f91c050780fbbb74e4137b9de83072244b` before native launch and after tray Exit.
