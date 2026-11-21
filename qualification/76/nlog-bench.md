# OPERON-BENCH NLog qualification

All ten noninteractive probe runs exited 0 with empty stderr on OPERON-BENCH, Windows 11 x64 build 26200. Session 1 was active and unlocked on WinSta0/Default before every launch. The bench used the isolated x64 .NET SDK 11.0.100 and Microsoft.NETCore.App 11.0.0 with fresh synthetic NTFS paths. Only the two restart runs shared a path.

The bench verified source `a95fc58883652942f3dd92cfc7c548f0d4da8c90` through ProductVersion `1.0.0+a95fc58883652942f3dd92cfc7c548f0d4da8c90` and verified ZIP SHA-256 `c04ded5a5d96a0ae2adc6b5c6cb375f21d88f04015096930a473675d51f5d7ad` before each launch.

| Scenario | Probe shutdown | Sampled peak including active and sentinel | Probe peak including active | After drain |
| --- | ---: | ---: | ---: | ---: |
| Filter | 15 ms | 5,960 B | — | — |
| Pressure | 10 ms | 31,381 B | 34,136 B | 29,967 B |
| Startup | 14 ms | 71 B | — | — |
| Idle | 15 ms | 321 B | — | — |
| Deny | 2 ms | 45 B | — | — |
| Active write denial | 20 ms | 620 B | — | — |
| Production | 13 ms | 1,966,287,316 B | 1,966,933,075 B | 1,961,297,777 B |
| UTC minute rollover | 10 ms | 611 B | — | — |
| Restart first | 10 ms | 15,846 B | 15,837 B | 15,837 B |
| Restart repeat | 25 ms | 31,670 B | 31,661 B | 31,661 B |

The first sampling column is the bench's independent measurement of all log files at roughly 100 ms intervals. The probe measured managed files, including its active log, during its write loop. The production scenario emitted 263,000 TRACE records. The scaled pressure run emitted 450 records.

The independent file check found 21 emitted JSON events with the correct severity distribution from TRACE through FATAL. Expired fixture records disappeared at startup and after 6,963 ms idle. The unrelated sentinel survived. An exclusive open reported five health errors, and a native NTFS lock on an active log reported two. The write after lock release succeeded. The six prior log files were byte-identical after restart, including the prior active log under its new archive name.

The event stamped `2026-11-20T21:19:29.0440268Z` was in the prior-period archive. The event stamped `2026-11-20T21:20:00.1069632Z` was in the active file. The subsequent host UTC-midnight check passed using the same candidate. [UTC-day rollover and independent timing](TeleVault-76-a95fc58-UTC-midnight.md) [Probe and local results](nlog-bridge.md)
