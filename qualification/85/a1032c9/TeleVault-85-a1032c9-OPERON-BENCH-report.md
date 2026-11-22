# TeleVault #85 — Windows synthetic diagnostic smoke

**Result: PASS.** No diagnostic writer defect reproduced. Native Settings showed **Diagnostics ready**, and the bundled writer produced structured JSONL. The deliberately invalid archive failed safely with the expected structured failure event.

## Provenance and isolation

- Test window: 2026-11-21, approximately 21:41–21:54 UTC. OPERON-BENCH, active physical MAC `00-15-5D-E8-76-5A`, Windows 11 Pro 25H2 build `26200.9974`, x64, active unlocked console (`WinSta0\Default`). Reverified identity, SDK, and resident inventory before each application dispatch.
- Taildrop candidate: `TeleVault-85-a1032c9-win-x64-development.zip`. Verified ZIP SHA-256 `c87de8edaa42ef818445052f502d4a42dd277799ecaecc8ebf90550b5df3f39d` and extracted `TeleVault.dll` ProductVersion `1.0.0+a1032c993839ff5860b7efe4aab847000b74174e`.
- Used the persistent isolated x64 SDK `11.0.100` via `DOTNET_ROOT_X64`; the isolated `Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App`, and `Microsoft.AspNetCore.App` frameworks were all `11.0.0`.
- Before dispatch there was no TeleVault resident and the actual `%LOCALAPPDATA%\TeleVault\logs` directory and threshold file were absent. Absolute scratch profiles began absent and were later created on NTFS under an owner-only ACL. Copied a manifest-verified synthetic archive with zero Telegram account or registration rows; the scratch profile had no Telegram sessions. No live Telegram, reboot, protocol-handler changes, or GitHub writes.

## CLI and native Settings

| Case | Observed |
| --- | --- |
| Offline `--log-level` | Query `TRACE`, write `DEBUG`, read back `DEBUG`, and restore `TRACE`: exit `0`, selected level on stdout, empty stderr. Invalid value: exit `2`, empty stdout, expected allowed-values usage on stderr. `Start-Process` with redirected streams and process `.ExitCode`; no resident, residual listener, or scratch profile after each. |
| Resident, worker running | Native level `TRACE`, exact actual diagnostic folder, and `Diagnostics ready`. CLI query `TRACE`, cross-profile set `WARN`, native selection `DEBUG` confirmed by CLI, then CLI back to `TRACE`. Valid calls exited `0` with empty stderr; the same resident and loopback listeners remained. |
| Resident, worker stopped | Native Stop released archive/SQLite locks, dropped all candidate listeners, and disabled Open browser. Cross-profile query `TRACE`; CLI set `INFO` reflected natively; native `DEBUG` and `FATAL` confirmed by CLI; CLI restored `TRACE`. Controls did not start the worker, foreground the app, change Edge tab/window counts, or create a secondary profile. A cross-profile control also left the native window minimized. |
| Ordinary activation and restart | Same- and cross-profile ordinary launches each returned exit `0`, restored the same native window to foreground, and left one stopped resident without opening a browser or creating a second profile. Explicit native Start restarted the worker in that resident and restored loopback-only listening. |
| Persistence and exit | Native `DEBUG` remained after tray Exit (exit `0`), offline query, and a new native launch. Reopen auto-started the worker. CLI set `TRACE` again; Settings showed `Diagnostics ready`; final tray Exit returned `0`. |
| Independent invalid archive | New private profile with deliberately mismatched archive identity. Native status `Archive worker could not start`, Start enabled, Open browser disabled, no listener or additional Edge tab; diagnostics remained ready. JSONL contained `WorkerStartFailed`, `ERROR`, `InvalidData`. Tray Exit returned `0`. |

Stock Edge remained the default. Both automatic starts emitted `BrowserOpened`; reopen added one tab and Edge had established connections to that exact worker listener. Read-only accessibility inspection of the single visible, exact-title synthetic TeleVault document found the expected Settings, Chats, and Archive controls. No unrelated document was read, navigated, or closed. Existing Edge window identities and protocol associations were preserved.

## JSONL and cleanup

- **60 app-generated records** across seven rotated files and `active.log` (present, 1,739 bytes at audit). The initially idle empty `active.log` was not a writer failure: valid startup rows were in a minute-rollover file. Fixed fields passed presence/type checks; timestamps were UTC `+00:00`; `version` was `1.0.0.0`, `build` matched ProductVersion, and string sequences were contiguous and timestamp-ordered within 15 launch IDs.
- Representative allowed `LaunchStarted` schema, all JSON strings: `build`, `component`, `event`, `launch`, `level`, `sequence`, `timestamp`, `version`. `launch`, `request`, `operation`, and `serviceRun` identifiers were opaque 32-character hexadecimal values where present. No raw IDs are included in this report.
- Correlated eight complete control pairs and three complete activation pairs across distinct sender/resident launches. Two level-transition pairs were one-sided: switching to `WARN` filters the INFO acknowledgment, while switching from `FATAL` to `TRACE` filters the INFO send. Three complete worker runs had matching `Starting → Started → Stopping → Stopped` records, two in the first resident and one after reopen. The independent invalid-archive run had the expected failure event.
- No injected synthetic path marker, raw absolute Windows path, loopback origin, or tested token marker occurred in JSONL. All six GUI stdout/stderr files across three launches were empty; no Log4j status output or writer exception was observed. The invalid level's usage diagnostic was the only expected CLI stderr.
- No TeleVault resident or listener was left. No pre-existing threshold bytes existed. The final offline CLI set `TRACE`; generated diagnostics were preserved in verified owner-only NTFS evidence and removed from the actual log location, returning the initially absent diagnostic directory and threshold to baseline. No prior evidence was overwritten.
- Captured the native Settings diagnostic strip once and visually inspected it on the bench: `TRACE` and `Diagnostics ready` are legible; the absolute diagnostic folder value is masked. No browser or desktop screenshot was taken.
