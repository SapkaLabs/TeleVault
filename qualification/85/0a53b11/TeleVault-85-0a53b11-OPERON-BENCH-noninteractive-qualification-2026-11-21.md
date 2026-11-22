# TeleVault #85 / draft PR #98 — noninteractive qualification

**PASS — 10/10 exits were 0 on OPERON-BENCH on 2026-11-21 UTC.** No stderr or crashes. This report covers only the supplied noninteractive probes; no GUI or live tests were run. No system clock, unrelated applications, existing `%LOCALAPPDATA%\TeleVault\logs`, or GitHub state was changed.

## Identity and per-run gates

- Source `0a53b11e6403cb8916778cdd3ede6a3ac9f99b87`; all four target DLL ProductVersions: `1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87`.
- Before each probe, checked hostname `OPERON-BENCH`, active MAC `00-15-5D-E8-76-5A`, Windows 11 Pro build `26200.9974`, and active/unlocked interactive console session 1 (WTSActive, unlock flag 1).
- Both supplied ZIPs were already present, and each full ZIP was rehashed before every probe. Both extracted copies of each target DLL were rehashed and their exact ProductVersions verified. The probe EXE and DLL were also checked against the verified qualification ZIP before every launch.
- `DOTNET_ROOT_X64=%LOCALAPPDATA%\TeleVault-Bench\Toolchain\dotnet-sdk-11.0.100-win-x64`; verified each time: .NET x64 host, `Microsoft.AspNetCore.App 11.0.0`, `Microsoft.NETCore.App 11.0.0`, `Microsoft.WindowsDesktop.App 11.0.0` from that toolchain.
- Launched the qualification ZIP's `TeleVault.DiagnosticIntegrationProbe.exe <scenario> <absolute-root>` hidden; fresh nonexistent local fixed NTFS roots for every case except `restart-repeat`, which reused only `restart-first`'s root.

| Artifact | Verified SHA-256 |
|---|---|
| TeleVault-85-0a53b11-win-x64-development.zip | 09bc6cce0d7f602fb520c4305d65d40e794a8563a78e24c4a2e6c3d6063e74ea |
| TeleVault-85-0a53b11-qualification.zip | 46803c3d3fb29a040eec21ffc9036470ce8e69b670f9102bf38ff2aef2beee32 |
| development/TeleVault.dll | 338ac4ba4b52199e031f3f8bfe152ffbe68cd469f4b5ca1c2c766528ac82da29 |
| development/TeleVault.Worker.dll | bc03cb9d15f8db440f9fc89e1da0ccb3ecc0648edc19b337eddcf65f7757eb43 |
| qualification/TeleVault.dll | 338ac4ba4b52199e031f3f8bfe152ffbe68cd469f4b5ca1c2c766528ac82da29 |
| qualification/TeleVault.Worker.dll | bc03cb9d15f8db440f9fc89e1da0ccb3ecc0648edc19b337eddcf65f7757eb43 |

## Exit and footprint evidence

All sizes are bytes (apparent file lengths, not allocated disk blocks). Peak columns are sampled lower bounds (nominal 150 ms polling plus enumeration time, with baseline and final snapshots); the probe's own production-owned-log figures are reported separately. `.log` totals include `active.log` and the unrelated control; active columns are subsets, not additive. Root totals also include non-log files such as configuration and the capture database. `Drain` is the in-probe reported shutdown duration, when emitted; the process wall time is measured separately and is not a shutdown-only measurement.

| Case | Preflight UTC | Process start UTC | Process exit UTC | Exit | Wall ms | Drain ms | Samples | Root peak / final B | Logs peak / final B | Active peak / final B | Stderr B |
|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| thresholds | 21:49:35.8861253 | 21:49:35.9363044 | 21:49:43.4050705 | 0 | 7468 | 17 | 38 | 11865 / 11865 | 10718 / 10718 | 1848 / 1848 | 0 |
| startup | 21:49:57.2437060 | 21:49:57.2853291 | 21:50:00.0851823 | 0 | 2799 | 17 | 20 | 1445 / 1417 | 303 / 275 | 248 / 0 | 0 |
| idle | 21:50:00.3244228 | 21:50:00.3264952 | 21:50:10.0930469 | 0 | 9766 | 19 | 64 | 1446 / 1170 | 303 / 27 | 248 / 0 | 0 |
| queue | 21:50:10.3085311 | 21:50:10.3104121 | 21:50:12.2383640 | 0 | 1927 | 271 | 15 | 34297 / 34297 | 33155 / 33155 | 3752 / 3752 | 0 |
| deny | 21:50:12.4533387 | 21:50:12.4553890 | 21:50:14.1278202 | 0 | 1672 | 17 | 13 | 1876 / 1876 | 736 / 736 | 709 / 709 | 0 |
| capture | 21:50:14.3205920 | 21:50:14.3222456 | 21:50:30.4183383 | 0 | 16096 | 17 | 104 | 939888 / 370504 | 4784 / 4784 | 1128 / 1128 | 0 |
| production | 21:50:30.6384861 | 21:50:30.6404506 | 21:51:39.3038836 | 0 | 68663 | Not reported | 434 | 1981428789 / 1980131009 | 1981427640 / 1980129860 | 16777537 / 15479871 | 0 |
| boundary | 21:51:39.7138694 | 21:51:39.7157611 | 21:52:01.1026996 | 0 | 21386 | Not reported | 137 | 2098 / 2098 | 949 / 949 | 461 / 461 | 0 |
| restart-first | 21:52:01.3448772 | 21:52:01.3466511 | 21:52:03.0634398 | 0 | 1716 | 13 | 13 | 1909 / 1909 | 735 / 735 | 708 / 708 | 0 |
| restart-repeat | 21:52:03.3049455 | 21:52:03.3078860 | 21:52:05.0521697 | 0 | 1744 | 12 | 13 | 2617 / 2617 | 1443 / 1443 | 708 / 708 | 0 |

## Observed results

- **Thresholds:** all six passed; 21 correlated records.
- **Startup / idle:** expired old logs in 1,056 ms at startup and 7,865 ms while idle, including drain.
- **Queue / deny:** bounded queue reported 78,957 overflow drops and drained in 271 ms; native write denial reported three health signals and one dropped record.
- **Capture:** used the supplied synthetic offline Telegram connector, with no live Telegram/network exercise. The in-probe TRACE exclusion check passed; a safe I/O retry committed receipt 2 (checkpoint). No canary values or log content are in this report.
- **Production:** 6,000,000 typed records. Started with 61948649472 bytes free (minimum: 5 GiB), and exited naturally in 68,663 ms. Probe peak owned logs: 1,981,441,408 B including active; after drain: 1,980,129,833 B including active. Probe reported 68,505 ms for the production run, not a separate drain interval.
- **Boundary:** observed UTC minute rollover from 21:51:41.5135192 to 21:52:01.0388160 on 2026-11-21. Both timestamps are on the same UTC calendar day; this is not a UTC date-boundary pass. No separate shutdown interval was emitted.
- **Restart:** first and repeat used the identical root; both launches were retained in the shared namespace (1,416 B owned logs).
- **Unrelated controls:** the unrelated 27-byte `unrelated.log` remained present in all nine distinct roots, with matching SHA-256 across them. No raw logs are included.

## Exact probe stdout

Decoded output is reproduced verbatim below (line endings rendered as Markdown). Every stderr stream was empty; there was nothing to redact and no crash output.

### thresholds

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 17 ms
All six thresholds passed with 21 correlated records
```

### startup

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 17 ms
startup expired old logs in 1056 ms including drain
```

### idle

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 19 ms
idle expired old logs in 7865 ms including drain
```

### queue

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Overflow dropped 78957 records before bounded drain
Drain completed in 271 ms
```

### deny

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 17 ms
Native write denial produced 3 health signals and 1 dropped records
```

### capture

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 17 ms
Trace excluded all capture canaries. A safe I/O retry led to committed receipt 2.
```

### production

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Production peak 1981441408 B incl. active from 6000000 records in 68505 ms
Production after drain 1980129833 B
```

### boundary

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
UTC rollover 2026-11-21T21:51:41.5135192+00:00 to 2026-11-21T21:52:01.0388160+00:00
```

### restart-first

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 13 ms
```

### restart-repeat

```text
ProductVersion 1.0.0+0a53b11e6403cb8916778cdd3ede6a3ac9f99b87
Drain completed in 12 ms
Retained both launches in a shared namespace totaling 1416 B
```
