# TeleVault #85 — noninteractive qualification

**PASS — 10/10 exits were 0 on OPERON-BENCH on 2026-11-21 UTC (November 22, 2026 bench local time).** All stderr streams were empty; no harness errors or probe crashes were observed. Only the supplied synthetic noninteractive probes were run. No UI, live Telegram, reboot, GitHub writes, clock changes, or changes to existing applications or real TeleVault logs were part of this run. Prior qualification evidence was left untouched.

## Identity and per-run gates

- Source `bff393c82f305c14a7bd3d424975c0a6adaa4769`; all four target DLL copies and the probe DLL reported ProductVersion `1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769` in every preflight.
- Before each probe, checked hostname `OPERON-BENCH`, active MAC `00-15-5D-E8-76-5A`, Windows 11 Pro build `26200.9974`, and active/unlocked interactive console session 1 (WTSActive, unlock flag 1).
- Both Taildrop ZIPs were rehashed before every probe. Both extracted copies of each target DLL and the qualification probe DLL were checked against pinned hashes and ProductVersions. The probe EXE and DLL were also checked against their entries in the verified qualification ZIP before every launch.
- `DOTNET_ROOT_X64=%LOCALAPPDATA%\TeleVault-Bench\Toolchain\dotnet-sdk-11.0.100-win-x64`; verified each time: SDK `11.0.100`, x64 host, `win-x64` RID, and `Microsoft.AspNetCore.App 11.0.0`, `Microsoft.NETCore.App 11.0.0`, `Microsoft.WindowsDesktop.App 11.0.0` from that isolated toolchain.
- Launched the qualification ZIP's `TeleVault.DiagnosticIntegrationProbe.exe <scenario> <absolute-root>` hidden. All roots were fresh, nonexistent directories on local fixed NTFS, except `restart-repeat`, which reused only `restart-first`'s root.

| Artifact | Verified SHA-256 |
|---|---|
| TeleVault-85-bff393c-win-x64-development.zip | 406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f |
| TeleVault-85-bff393c-qualification.zip | 3cfec42f298c5ec1e99527dfcef08706bb7df286a67c2e372e8a3f1281d5a9eb |
| development/TeleVault.dll | ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e |
| development/TeleVault.Worker.dll | 4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9 |
| qualification/TeleVault.dll | ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e |
| qualification/TeleVault.Worker.dll | 4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9 |
| qualification/TeleVault.DiagnosticIntegrationProbe.dll | 3009e09a1eb2146004acaa45848678c592886e4650b22226f7134e903f298160 |

## Exit and footprint evidence

All sizes are bytes (apparent file lengths, not allocated disk blocks). Peak columns come from non-atomic directory sampling (nominal 150 ms polling plus enumeration time, with baseline and final snapshots), not from an instantaneous measurement. The probe's own production-owned-log figures are reported separately. `.log` totals include `active.log` and the unrelated control; active columns are subsets, not additive. Root totals also include non-log files such as configuration and the capture database. `Drain` is the in-probe shutdown duration when emitted; wall time covers the whole process, not just shutdown.

| Case | Preflight UTC | Process start UTC | Process exit UTC | Exit | Wall ms | Drain ms | Samples | Root peak / final B | Logs peak / final B | Active peak / final B | Stderr B |
|---|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| thresholds | 22:01:36.6926439 | 22:01:36.7694782 | 22:01:43.8038451 | 0 | 7035 | 12 | 44 | 11865 / 11865 | 10718 / 10718 | 1848 / 1848 | 0 |
| startup | 22:01:44.0432329 | 22:01:44.0432329 | 22:01:46.1123189 | 0 | 2067 | 18 | 16 | 1445 / 1417 | 303 / 275 | 248 / 0 | 0 |
| idle | 22:01:46.3331036 | 22:01:46.3331036 | 22:01:56.0576241 | 0 | 9727 | 16 | 63 | 1446 / 1170 | 303 / 27 | 248 / 0 | 0 |
| queue | 22:01:56.2988716 | 22:01:56.3023127 | 22:01:58.3314601 | 0 | 2030 | 301 | 15 | 34649 / 33825 | 33507 / 32683 | 3283 / 3283 | 0 |
| deny | 22:01:58.5572350 | 22:01:58.5592399 | 22:02:00.3016960 | 0 | 1743 | 17 | 13 | 1876 / 1876 | 736 / 736 | 709 / 709 | 0 |
| capture | 22:02:00.5271221 | 22:02:00.5291334 | 22:02:16.7029975 | 0 | 16173 | 15 | 104 | 841010 / 370506 | 4786 / 4786 | 1128 / 1128 | 0 |
| production | 22:02:16.9234523 | 22:02:16.9234523 | 22:03:27.5562142 | 0 | 70631 | Not reported | 446 | 1998711395 / 1980131009 | 1998710246 / 1980129860 | 16777310 / 14974234 | 0 |
| boundary | 22:03:28.0213857 | 22:03:28.0213857 | 22:04:01.0803227 | 0 | 33061 | Not reported | 211 | 2098 / 2098 | 949 / 949 | 461 / 461 | 0 |
| restart-first | 22:04:01.3854997 | 22:04:01.3854997 | 22:04:03.1380221 | 0 | 1761 | 13 | 14 | 1909 / 1909 | 735 / 735 | 708 / 708 | 0 |
| restart-repeat | 22:04:03.3958757 | 22:04:03.3998946 | 22:04:05.1350332 | 0 | 1744 | 27 | 13 | 2617 / 2617 | 1443 / 1443 | 708 / 708 | 0 |

## Observed results

- **Thresholds:** all six passed; 21 correlated records.
- **Startup / idle:** expired old logs in 364 ms at startup and 7,933 ms while idle, including drain.
- **Queue / deny:** the bounded queue reported 78,957 overflow drops and drained in 301 ms; native write denial reported three health signals and one dropped record.
- **Capture:** the supplied synthetic offline Telegram connector passed the in-probe TRACE exclusion check. A safe I/O retry committed receipt 2. This report includes no canary values or log content.
- **Production:** 6,000,000 typed records. Started with 59,258,703,872 bytes free (required: more than 5 GiB) and exited naturally in 70,631 ms. Probe-reported peak owned logs: 1,981,925,760 B including active; after drain: 1,980,129,833 B. Probe-reported production duration: 70,441 ms, not a separate drain interval.
- **Boundary:** observed the UTC minute rollover from 22:03:29.8076043 to 22:04:01.0329801 on November 21, 2026. Both timestamps are on the same UTC date. This result does not cover the separately scheduled actual date-boundary test.
- **Restart:** first and repeat used the identical root; both launches were retained in the shared namespace (1,416 B of owned logs).
- **Unrelated controls:** the 27-byte `unrelated.log` remained present in all nine distinct roots, with matching SHA-256 across them. Raw logs and private evidence paths are not included.

## Exact probe stdout

Decoded output is reproduced verbatim below (line endings rendered as Markdown). Every stderr stream was empty; nothing was redacted from stdout.

### thresholds

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 12 ms
All six thresholds passed with 21 correlated records
```

### startup

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 18 ms
startup expired old logs in 364 ms including drain
```

### idle

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 16 ms
idle expired old logs in 7933 ms including drain
```

### queue

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Overflow dropped 78957 records before bounded drain
Drain completed in 301 ms
```

### deny

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 17 ms
Native write denial produced 3 health signals and 1 dropped records
```

### capture

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 15 ms
Trace excluded all capture canaries. A safe I/O retry led to committed receipt 2.
```

### production

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Production peak 1981925760 B incl. active from 6000000 records in 70441 ms
Production after drain 1980129833 B
```

### boundary

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
UTC rollover 2026-11-21T22:03:29.8076043+00:00 to 2026-11-21T22:04:01.0329801+00:00
```

### restart-first

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 13 ms
```

### restart-repeat

```text
ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769
Drain completed in 27 ms
Retained both launches in a shared namespace totaling 1416 B
```
