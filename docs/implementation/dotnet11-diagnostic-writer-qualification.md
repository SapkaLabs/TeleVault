# Windows diagnostic writer qualification

[#76](https://github.com/SapkaLabs/TeleVault/issues/76) qualified NLog 6.2.2 with its MethodCallTarget and the Apache Log4j 2.26.1 rolling appender under IKVM 8.16.3. The standalone package ran without an external JRE. On Windows 11 x64 build 26200, the 263,000-record run peaked at 1,966,933,075 bytes including the active file, scaled idle expiry took 6,963 ms, and the writer recovered after native NTFS write denial. [Qualification findings](https://github.com/SapkaLabs/TeleVault/issues/76#issuecomment-7050969915) · [Seven-day expiry](https://github.com/SapkaLabs/TeleVault/issues/76#issuecomment-7051275593) · [Deployment evidence](https://github.com/SapkaLabs/TeleVault/issues/76#issuecomment-7051334951)

The [standalone probe](../../scripts/windows/qualification/DiagnosticWriterProbe/README.md) and the desktop use the same package versions and retention policy. The app writes owner-private JSON Lines at `%LOCALAPPDATA%\TeleVault\logs`. It filters typed events before a 1,024-record queue. Settings shows cumulative write or preference failures and dropped records. The desktop gives the writer up to three seconds to initialize before opening the archive. The app limits its diagnostic drain to one second and gives the archive worker and any archive move the other three seconds of the Windows end-session budget.

Use native Settings or the Windows CLI to read or change the effective threshold. CLI success prints the selected uppercase level with exit code 0. Invalid input returns 2 and an I/O or resident request failure returns 1. The commands work without starting the worker. Run from a command shell that waits for GUI-subsystem programs or redirect stdout and wait for the process.

```powershell
Start-Process .\TeleVault.exe -ArgumentList '--log-level' -Wait -NoNewWindow
Start-Process .\TeleVault.exe -ArgumentList '--log-level', 'DEBUG' -Wait -NoNewWindow
```

The basis for file names is a UTC day and minute. The appender seals up to 16 MiB segments and schedules a rollover each UTC minute so age eviction also runs when the writer is idle. Startup seals a previous active file. Log4j owns deletion of expired and oldest segments matching `televault.*.log`. The 2,000,000,000-byte budget reserves space for an active and a crossing segment, plus record overhead. [Rolling file configuration](https://logging.apache.org/log4j/2.x/manual/appenders/rolling-file.html) · [JSON layout configuration](https://logging.apache.org/log4j/2.x/manual/json-template-layout.html)

## Earlier candidates

The first probes ran as framework-dependent .NET 11 console programs on Windows 11 Pro x64 build 26300 with SDK 11.0.100 and runtime 11.0.0. They used disposable directories, synthetic trace records, and the file lifecycle supplied by each library.

```powershell
dotnet run --project dotnet/qualification/DiagnosticWriter -c Release
```

| Candidate | Setup | Observed result |
| --- | --- | --- |
| NLog 6.2.2 (BSD-3-Clause) | Standard FileTarget. UTC day, 8,192-byte rollover, seven-day archive age, no count limit. Two same-day writer lifecycles with a 49,152-byte test budget. | Peak and final 493,440 B including the active file. The oldest record remained, and an unrelated file survived. FATAL-only filtering emitted exactly one fatal record. |
| Serilog.Sinks.File 7.0.0 (Apache-2.0) | Daily and size rolling, 8,192-byte segments, seven-day archive age, no count limit. Same budget probe. | Peak and final 493,948 B. The oldest record remained, and an unrelated file survived. |
| MMP.RollingFiles 1.0.0 (Apache-2.0) | UTC daily and size rolling. Reserved one 8,192-byte active segment from the 49,152-byte budget. Enabled seven-day retention and startup sealing. | Peak sampled 50,400 B and 42,336 B after drain. The oldest record was evicted. An expired file stayed during a no-write interval, then disappeared within 25 ms of an explicit roll. The pinned implementation schedules pruning after rolls. |
| TSLAppLogger 3.5.5 (MIT) | Synthetic TRACE, 1 MiB rollover, 2 MiB aggregate budget, seven-day retention, archiving disabled, console disabled and one-second self-health interval. | Sampled 4,472,871 B while writing and 6,043,081 B after the second shutdown. Both shutdown calls took about five seconds. This configuration failed the budget test. |
| Log2 1.0.0 (MIT) | Inspected public API in the NuGet assembly. | The shipped `WithFile` exposes per-file size and file count. It lacks the age and total-size options shown in the package README. |

The tests resolve the measured cases only. A file count cannot substitute for aggregate retention. MMP.RollingFiles excludes the current segment from pruning and would require an active-file reserve. Its explicit-roll result does not demonstrate autonomous idle expiry. TSLAppLogger's time-shift result reused the volume from the budget pass and did not isolate age from budget cleanup.

Integrated acceptance measures startup cleanup, idle expiry, sustained TRACE, unrelated-file preservation, bounded shutdown, and failure visibility on the Windows release candidate. [Integrated qualification probe](../../scripts/windows/qualification/DiagnosticIntegrationProbe/README.md) · [Full diagnostic contract](../specs/windows-diagnostic-logging.md)

## Source references

- [NLog FileTarget](https://github.com/NLog/NLog/blob/d9ebf823ee8ba54977c336709928a96ea58c6259/src/NLog/Targets/FileTarget.cs)
- [Serilog file sink at v7.0.0](https://github.com/serilog/serilog-sinks-file/tree/53280f51d74deaa3e1bcde686a1653737832422d)
- [MMP.RollingFiles pruner](https://github.com/mmpworks/MMP.RollingFiles/blob/cd7e5afe590a6d8a69ebd6c22a4e0453d8465b63/packages/dotnet/MMP.RollingFiles/Internal/RollingFilePruner.cs)
- [TSLAppLogger 3.5.5](https://www.nuget.org/packages/TSLAppLogger/3.5.5)
- [Log2 1.0.0](https://www.nuget.org/packages/Log2/1.0.0)
