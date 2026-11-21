# TeleVault #76 UTC-midnight rollover

**Actual UTC-midnight qualification remains pending.** The candidate exited 0 and rolled over at the bench's UTC date change. The bench clock was about 195 ms fast. The new event was stamped only 87 ms into November 21 on the bench. Independent NTP measurements place that event at approximately 23:59:59.892 UTC on November 20, about 108 ms before reference midnight.

## Preflight

- Host `OPERON-BENCH`, Windows 25H2 build `10.0.26200.9711`.
- Native read-only checks confirmed active WTS session 1, process window station `WinSta0`, thread desktop `Default`, and input desktop `Default`. The launcher repeated the checks immediately before launch.
- Installed x64 .NET SDK `11.0.100`, with `DOTNET_ROOT_X64` and `DOTNET_ROOT` both set to `%LOCALAPPDATA%\TeleVault-Bench\Toolchain\dotnet-sdk-11.0.100-win-x64`.
- Source commit `a95fc58883652942f3dd92cfc7c548f0d4da8c90`. Extracted `DiagnosticWriterProbe.dll` ProductVersion `1.0.0+a95fc58883652942f3dd92cfc7c548f0d4da8c90`.
- Download `TeleVault-76-a95fc58-NLogProbe.zip`. Recomputed SHA-256 `c04ded5a5d96a0ae2adc6b5c6cb375f21d88f04015096930a473675d51f5d7ad` matched the supplied digest.
- The archive was extracted into fresh fixed local NTFS scratch. The absolute output path was absent before launch and the probe created it. The probe launched once with the `boundary` argument, window creation disabled, and redirected stdout and stderr. The Windows clock was left unchanged.

## Run timing

| Event | Bench UTC clock |
| --- | --- |
| Scheduled launch | 2026-11-20T23:59:40.0000000Z |
| Launch invoked | 2026-11-20T23:59:40.0030568Z |
| Process start | 2026-11-20T23:59:40.0284457Z |
| Process exit | 2026-11-21T00:00:00.1234084Z |

Exit code `0`. Stderr was empty. Stdout follows.

```text
Scheduled UTC rollout preserved both periods: 2026-11-20T23:59:41.4690524Z to 2026-11-21T00:00:00.0874378Z
Stop elapsed 25 ms
```

## File evidence

| File | Only JSON event marker | Event timestamp decoded from JSON | NTFS last write in bench UTC |
| --- | --- | --- | --- |
| `televault.2026-11-20-23-59-00.01.log` | `before-minute-boundary` | 2026-11-20T23:59:41.4750000Z | 2026-11-20T23:59:41.4846984Z |
| `active.log` | `after-minute-boundary` | 2026-11-21T00:00:00.0870000Z | 2026-11-21T00:00:00.0874751Z |

The archive filename encodes the prior date and minute, `2026-11-20-23-59-00`. Each listed file contained exactly one JSON line. The archived event precedes the bench's date change and the active event follows it.

Archived synthetic event

```json
{"instant":{"epochSecond":1795219181,"nanoOfSecond":475000000},"thread":"Thread-0","level":"INFO","loggerName":"TeleVault.Qualification","message":"before-minute-boundary","endOfBatch":false,"loggerFqcn":"org.apache.logging.log4j.spi.AbstractLogger","threadId":1,"threadPriority":5}
```

Active synthetic event

```json
{"instant":{"epochSecond":1795219200,"nanoOfSecond":87000000},"thread":"Thread-0","level":"INFO","loggerName":"TeleVault.Qualification","message":"after-minute-boundary","endOfBatch":false,"loggerFqcn":"org.apache.logging.log4j.spi.AbstractLogger","threadId":1,"threadPriority":5}
```

The probe-created `unrelated.log` sentinel was observed at bench time `2026-11-20T23:59:40.3239214Z` and checked again after exit. Both reads showed the same nine bytes (`unrelated`), SHA-256 `c2703a7ddf6c74b39505339af20dd6dd4f0794720e038b78ba395600c72417d4`, and last-write timestamp `2026-11-10T23:59:40.3205916Z`.

## Clock comparison

The launch preflight accepted a subsecond discrepancy. A four-timestamp NTP comparison at bench time 23:58:52 measured the following offsets. The sign is reference time minus bench time.

| Reference | Offset | Estimated network round trip |
| --- | --- | --- |
| time.windows.com | −195.506 ms | 50.113 ms |
| time.cloudflare.com | −194.839 ms | 2.238 ms |
| time.google.com | −198.625 ms | 34.529 ms |

Cloudflare stripchart measurements immediately after the run were −196.150 ms and −196.056 ms. The lowest-latency prelaunch sample places process start at about `2026-11-20T23:59:39.834Z` UTC and exit at about `2026-11-20T23:59:59.929Z` UTC. The new event falls within the bench's measured lead, and both events estimate to November 20 in reference UTC. The candidate was not relaunched after the window.
