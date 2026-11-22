# TeleVault #85/#86 integrated diagnostic UTC-day rollover

**Probe and rollover evidence: PASS. Automated wrapper finalization: FAILED.** One invocation of the staged `Integrated8586` launch case ran in the requested window for the 2026-11-21 to 2026-11-22 UTC boundary. The evidence was verified after exit without a rerun. This is not an automated `qualification.json` pass.

## Launch and exit

- Target reference UTC: `2026-11-21T23:59:40.0000000Z`. Bench-clock wrapper entry: `2026-11-21T23:59:34.1005124Z`; launch-preflight receipt time: `2026-11-21T23:59:35.0493743Z`.
- The qualification apphost ran `boundary` with the fresh absolute local NTFS output path. The exact integrated case uses the built-in one-second wait after observing the old roll. No standalone #76 case ran.
- Bench clock: request `2026-11-21T23:59:40.3467220Z`; child start `2026-11-21T23:59:40.3993197Z`; child exit `2026-11-22T00:00:01.0579859Z`; wrapper exit `2026-11-22T00:00:01.2118825Z`.
- Reference UTC child start: `2026-11-21T23:59:40.0623954Z` to `2026-11-21T23:59:40.1230462Z`. Reference UTC child exit: `2026-11-22T00:00:00.7210616Z` to `2026-11-22T00:00:00.7817124Z`.
- OPERON-BENCH and the specified up Ethernet MAC matched. Windows 11 Pro 25H2 build `26200.9974`. At launch the runner and child matched session 1, active and unlocked RDP, `WinSta0` with both thread and input desktops `Default`.
- Probe exit code `0`; stderr empty; stdout status: `UTC rollover 2026-11-21T23:59:54.8046520+00:00 to 2026-11-22T00:00:01.0370831+00:00` (bench clock). No TeleVault app, worker, or diagnostic probe process remained. Synthetic data only; no live Telegram.

## Records and reference UTC

| File | Record | Event on bench clock | Conservative reference UTC interval |
|---|---|---|---|
| `televault.2026-11-21-23-59-00.01.log` | `WorkStarted`, sequence 1 | `2026-11-21T23:59:54.8047482Z` | `2026-11-21T23:59:54.4678239Z` to `2026-11-21T23:59:54.5284747Z` |
| `active.log` | `WorkStarted`, sequence 2 | `2026-11-22T00:00:01.0370841Z` | `2026-11-22T00:00:00.7001598Z` to `2026-11-22T00:00:00.7608106Z` |

Each file held exactly one matching record. Both reference intervals fall wholly on their respective UTC dates. The unrelated `unrelated.log` remained unchanged: 27 bytes, last-write time `2026-11-13T23:59:49.0885886Z` on the bench clock, SHA-256 `e993e495916de17da32442f0e5a197319f0749fee910eeb854691e32c750bc65` before and after.

Cloudflare and Google NTP both bracketed the records. Offset is reference minus bench, in milliseconds; uncertainty includes network and server terms. The full before/after envelope plus 1 ms for event encoding is `[-336.924258, -276.273551] ms` (display rounded; interval calculations used unrounded values).

| Source | Before: offset +/- uncertainty (ms) | After: offset +/- uncertainty (ms) |
|---|---:|---:|
| `time.cloudflare.com` | -305.792350 +/- 28.518799 | -313.390200 +/- 22.534058 |
| `time.google.com` | -316.089250 +/- 19.591553 | -316.313950 +/- 19.606812 |

## Verified pins

The initial and launch preflights verified both staged ZIPs and the full inventories of their owner-only, read-only extracted inputs. Both TeleVault assemblies in both extracts, and the qualification probe DLL, reported ProductVersion `1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769`.

| File | SHA-256 |
|---|---|
| `TeleVault-85-bff393c-win-x64-development.zip` | `406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f` |
| `TeleVault-85-bff393c-qualification.zip` | `3cfec42f298c5ec1e99527dfcef08706bb7df286a67c2e372e8a3f1281d5a9eb` |
| `TeleVault.dll` | `ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e` |
| `TeleVault.Worker.dll` | `4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9` |
| `TeleVault.DiagnosticIntegrationProbe.dll` | `3009e09a1eb2146004acaa45848678c592886e4650b22226f7134e903f298160` |

The isolated `DOTNET_ROOT_X64` contained x64 SDK `11.0.100` and `Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App`, and `Microsoft.AspNetCore.App`, all `11.0.0`.

## Wrapper exception and missing evidence

The wrapper exited `1` at its final strict-mode pass expression: `The property 'exitCode' cannot be found on this object. Verify that the property exists.` Its `blocked.json` is present; `qualification.json` was not emitted. The wrapper reached this expression after its NTP bracketing and 25 ms wall/monotonic check, but the exact clock delta was not persisted. The separate `run.json` records probe exit `0`. The raw records, probe output, run and sentinel receipts, and both NTP receipts remain on the bench. The intervals and comparisons above were recomputed from that retained evidence; no raw files are included in the transfer.
