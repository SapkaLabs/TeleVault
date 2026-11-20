# Diagnostic writer probe

This executable tests NLog 6.2.2 with the in-process Log4j 2.26.1 rolling file appender for [TeleVault issue 76](https://github.com/SapkaLabs/TeleVault/issues/76). IKVM 8.16.3 and IKVM.Maven.Sdk 1.12.2 compile and load the Apache libraries within a framework-dependent .NET 11 process. The probe uses the class loader from the JSON template module to discover both the formatter and the core provider. It requires no separately installed JVM. NLog owns filtering and calls the appender through its supported MethodCallTarget delegate. Log4j owns file rollover and retention. The published probe is a qualification tool.

## Run on a disposable Windows profile

Use .NET SDK 11.0.100 to publish. Point `DOTNET_ROOT_X64` at the x64 .NET 11 runtime root if you use an isolated SDK. Allow at least 5 GB of available disk space for the production scenario. Use a fresh path on a local NTFS volume.

```powershell
$project = 'scripts/windows/qualification/DiagnosticWriterProbe/DiagnosticWriterProbe.csproj'
dotnet publish $project -c Release
$probe = Join-Path (Split-Path -Parent $project) 'bin/Release/net11.0/win-x64/publish/DiagnosticWriterProbe.exe'
$scratch = Join-Path $env:TEMP ('TeleVault-writer-' + [guid]::NewGuid().ToString('N'))
foreach ($scenario in @('filter', 'pressure', 'startup', 'idle', 'deny', 'write-deny', 'production', 'boundary')) {
    & $probe $scenario (Join-Path $scratch $scenario)
    if ($LASTEXITCODE) { throw "Writer probe failed in $scenario" }
}
$restart = Join-Path $scratch 'restarts'
foreach ($scenario in @('restart-first', 'restart-repeat')) {
    & $probe $scenario $restart
    if ($LASTEXITCODE) { throw "Writer probe failed in $scenario" }
}
```

| Scenario | Evidence |
| --- | --- |
| Filter | All six thresholds including FATAL-only, checked for exact severity and count in the written JSON Lines |
| Pressure | Scaled oldest-first eviction, current plus archived bytes, and latest evidence after drain |
| Startup | Old archived and previously active content expires on return after eight days |
| Idle | A newly seeded segment crosses a six-second expiry while the writer receives no records |
| Deny | A Windows file-share denial raises a health signal. The listener counts errors without emitting their detail. |
| Active write denial | A byte-range lock refuses a write to the active segment. The health listener counts the failure and the writer recovers after release. |
| Production | 263,000 TRACE records cross the 2 GB write volume. A sample every 32 records reports retained peak bytes, including active. |
| Boundary | A timed rollover seals the previous UTC period and retains the next period. Running immediately before UTC midnight exercises the day boundary. |
| Restarts | Two separate launches use the same retained namespace and retain evidence from both launches |

The Apache appender performs rollover and deletion. The probe configures startup, periodic and size triggers, newest-first traversal, last-modified expiry and accumulated-file-size filtering. The production policy reserves two 16 MiB segments plus maximum record overhead within the 2,000,000,000-byte budget. Its age threshold is seven days. Only the `televault.*.log` namespace participates in archive deletion. The probe counts the active file toward the measured peak.

The probe writes synthetic data, disables the JVM-style shutdown hook, and times explicit context shutdown. Report the tested threshold, sample frequency, cleanup latency, package size and deployment limitations. Production still needs the owner's one-instance lifecycle, app event allowlist, level persistence and the integrated parity checks. [Logging contract](../../../../docs/specs/windows-diagnostic-logging.md)

[NLog MethodCallTarget](https://nlog-project.org/documentation/v6.0.0/html/T_NLog_Targets_MethodCallTarget.htm) · [Apache Log4j rolling file configuration](https://logging.apache.org/log4j/2.x/manual/appenders/rolling-file.html) · [IKVM Maven SDK](https://github.com/ikvmnet/ikvm-maven)
