# Integrated diagnostic qualification

Build the probe from the same commit with the same configuration as the Windows candidate. It references the production desktop and worker assemblies. Before starting, compare their SHA-256 digests with the two DLLs from the app ZIP, verify their ProductVersion and record the app ZIP and probe ZIP SHA-256 values. Run on Windows 11 x64 with the .NET 11 base and ASP.NET Core shared frameworks. Use separate fresh local NTFS directories for each scenario.

The probe never starts the desktop window, opens a browser or contacts Telegram. The capture test supplies an in-memory Telegram client and writes a disposable SQLite archive. The production test requires at least 5 GB free and writes six million structured records through the real writer.

| Scenario | Checks |
| --- | --- |
| `thresholds` | All six persisted thresholds, FATAL-only selection, exactly 21 accepted trial events and version, UTC and ID fields |
| `startup` | An expired file is deleted when the writer starts |
| `idle` | A scaled age limit elapses while no further events are written |
| `queue` | A busy TRACE producer causes counted drops and drains within one second |
| `deny` | Native Windows byte-range denial increments health and drop counts, then a subsequent write succeeds |
| `production` | Sustained output reaches the production limit and samples the actual retained bytes including the active file |
| `boundary` | A native timed rollover preserves the old and new period. Schedule a separate run immediately before UTC midnight for calendar-day evidence. |
| `capture` | A synthetic capture failure preserves the checkpoint, then a correlated retry commits and excludes all canaries at TRACE |
| `restart-first`, `restart-repeat` | Two separate processes retain launch evidence in the same directory under one budget. Reuse only this scenario's initialized root. |

Native Settings, protected CLI handoff, restart and OS end-session are acceptance tests against the desktop executable. [Logging contract](../../../../docs/specs/windows-diagnostic-logging.md)
