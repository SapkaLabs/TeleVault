# NLog with library-managed file retention

The standalone probe routes NLog 6.2.2 through its supported `MethodCallTarget` delegate into Log4j 2.26.1 on IKVM 8.16.3. NLog applies the level threshold. Log4j supplies rollover and deletes by age and aggregate retained bytes. The call target delegates the write without walking or deleting log files. [Source](https://github.com/SapkaLabs/TeleVault/tree/a95fc58883652942f3dd92cfc7c548f0d4da8c90/scripts/windows/qualification/DiagnosticWriterProbe)

The Windows x64 framework-dependent package was built with .NET SDK 11.0.100. The DLL recorded source `a95fc58883652942f3dd92cfc7c548f0d4da8c90`; ZIP SHA-256 `c04ded5a5d96a0ae2adc6b5c6cb375f21d88f04015096930a473675d51f5d7ad`. It requires the installed .NET 11.0.0 runtime and carries the selected NLog, IKVM and Log4j DLLs. [Exact deployment inventory](nlog-deployment.md)

## Local Windows 11 results

PCMAIN ran Windows 11 Pro x64 build 26300.9974. All nine local scenarios exited zero. The standalone probe verified the emitted JSON severity at every threshold and wrote 21 exact records. An NTFS byte-range lock refused a live write and raised two health signals. After release, the writer accepted the next record while retaining the record from before denial. [Console results](nlog-local-results.txt)

The full-budget run wrote 263,000 synthetic TRACE records. The sampled retained peak was 1,977,658,072 bytes including the active file. Retained bytes after drain were 1,961,299,318. Idle expiry took 7,846 ms with the scaled six-second age limit. Combined shutdown ranged from 2 to 27 ms.

In a separate run of the same package, the first launch and six younger seeded files occupied 39,819 bytes before relaunch. The second launch evicted the oldest five seeded files and retained 35,622 bytes under the 49,152-byte scaled cap. The newest seeded file and the final event from both launches survived. [Restart pressure evidence](nlog-restart-pressure.json)

The same package applied the configured seven-day age limit at startup. A segment one minute older than seven days was removed. The segment one minute younger, two unrelated controls, and the last event from each launch survived. The managed footprint was 15,897 bytes before launch and 31,692 bytes after drain, both below the separate 32,768-byte archive threshold. [Exact timestamps and measurements](nlog-seven-day.json)

The ten delegated OPERON-BENCH scenarios passed on the same package. The same ZIP crossed the natural UTC date change on OPERON-BENCH with the Windows clock unchanged. The old JSON event and prior UTC date were in the rolled segment. The new date was in the active event, the unrelated sentinel was unchanged, and the probe exited 0 with empty stderr. The bench measured a roughly 195 ms NTP lead and estimated that the new event occurred 108 ms before the independent reference midnight. The raw report records that reference-time limitation. The ticket qualifies rollover against the Windows UTC clock that the writer uses. [Actual host-day rollover report](TeleVault-76-a95fc58-UTC-midnight.md) TeleVault production integration has its own diagnostic gates. [Windows 11 bench report](nlog-bench.md) [Qualification PR](https://github.com/SapkaLabs/TeleVault/pull/92)
