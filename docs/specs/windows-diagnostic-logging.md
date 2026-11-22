# Windows diagnostic logging

**First-collection gate.** Before the first live run with the owner's Telegram account, demonstrate on a synthetic Windows archive that a developer can explain a capture interruption, trace it to the correct build and application launch, and recover the relevant logs without exposing archive content. [Live qualification](https://github.com/SapkaLabs/TeleVault/issues/40) · [Owner's retention and sequencing decision](https://github.com/SapkaLabs/TeleVault/issues/75#issuecomment-7044190738)

## Requirements and defaults

The owner requires detailed leveled diagnostics, application session and version correlation, organization by day and launch, Windows GUI and console level controls, and framework-managed rotation and deletion. Start development builds at **TRACE** or **DEBUG**. Keep up to **seven days** within a shared budget of about **2 GB** and evict the oldest diagnostics first when either limit applies. TeleVault must configure an existing logging framework or supported plugin for the file lifecycle. A custom directory scanner, deletion task or cleanup script fails this requirement.

The following are proposed engineering defaults. Use **TRACE** for TeleVault's own instrumented targets in prerelease builds, including packaged release-mode binaries. Start a stable installation at **INFO** unless the owner has saved another level. Write structured JSON Lines to an owner-private `%LOCALAPPDATA%\TeleVault\logs\` folder alongside the default archive. This keeps diagnostics available when the archive is moved, offline or fails to open. Group by UTC day and identify every launch in each record. Multiple launches can share one day's files. The owner can locate the active folder from native Settings.

## Severity

The threshold includes the selected level and every more severe level. FATAL must be separately selectable, emitted and readable as FATAL even when the framework represents it internally as an error with a structured severity field.

| Level | When to record it | TeleVault example |
| --- | --- | --- |
| FATAL | Continuing would risk damage and the application must terminate safely. The component detecting the condition requests shutdown. | A writer-ownership invariant fails and safe isolation of further writes cannot be established. |
| ERROR | An operation failed and needs intervention. Other safe operations may continue. | Opening the configured archive fails and the owner must reconnect the drive. |
| WARN | A recoverable condition changes behavior or delays work. | Telegram requests a retry delay, or storage pressure pauses downloads. |
| INFO | A meaningful lifecycle or configuration change. | Service started or stopped, level changed, archive move completed. |
| DEBUG | Detail needed to explain a decision, retry or timing. | Work resumed at a durable checkpoint with an attempt number, count and elapsed time. |
| TRACE | Fine-grained events on approved code paths. | An archive batch was admitted, committed and then published to the reader. |

## Correlation and instrumentation

- Give each application process a fresh random diagnostic session ID at startup. Keep it across tray operations, midnight rotation and service Stop/Start. Give each service run a separate ID. A relaunch that hands off to the resident owner has its own process ID for correlation and a nonsecret request ID joining both sides. A Telegram session or browser grant must never serve as a diagnostic ID.
- Every record carries a UTC timestamp, severity, stable event name, component, app version, build identifier and diagnostic session ID. Add a process-local sequence number for ordering. Propagate operation IDs across async tasks and retries. Include safe outcome/error codes, elapsed times and aggregate counts when relevant.
- Instrument startup and single-instance handoff, browser launch, Stop/Start and OS shutdown, Telegram connection and retry state, capture/backfill/checkpoint commits, media and job progress, storage migration and recovery. Log actual commit or verification outcomes at the point they become true. Keep diagnostic files separate from durable archive history and browser replay.
- Use allowlisted fields at every level, including TRACE. Exclude login codes, credentials, Telegram session material, browser grants and launch URLs, account/chat/message identifiers, phone numbers, chat names, message/media contents and user paths. Map errors to safe codes and safe context before formatting. Enable dependency targets individually after checking their fields.

## Level controls and file lifecycle

- **Windows GUI.** Native Settings shows the effective level and offers all six thresholds while the internal service is running or stopped. Apply the change immediately to the resident application, persist the preference in the Windows owner's profile and surface a persistence or apply failure.
- **CLI proposal.** `TeleVault.exe --log-level` reports the current level. `TeleVault.exe --log-level DEBUG` sets the same preference as the GUI. Validate the value before changing state. When the owner instance is running, use its protected local handoff. When exited, update the saved preference for next launch. These commands must work without opening the reader or starting capture. Return a documented result and a failure exit code on invalid input.
- Use a stable, exclusive diagnostic-file namespace, daily rollovers and size-based segments small enough to bound a busy TRACE day. Count active and rolled diagnostic files across **all** launches. Proposed budget units are decimal GB (2,000,000,000 bytes). Specify the appender's actual segment granularity and peak disk footprint before qualification.
- Enforce expiry while running and on return after a long absence. No service is expected to delete files while TeleVault is exited. If a limit can be exceeded until a rotation, document and measure that interval and byte overrun. Retain the latest diagnostics within both limits. An arbitrary file count cannot establish elapsed-age expiry. Archive files, credentials and unrelated files are outside cleanup scope.
- Bound memory and disk usage under TRACE. Expose a dropped-record count or logging-health indication on queue overflow or write failure. Avoid repeatedly logging a failed log write into the same sink. Use a bounded flush during normal exit, OS shutdown and controlled FATAL shutdown. Forced process termination can lose buffered diagnostics. Archive correctness must hold if the log writer fails.

## Framework decision and qualification

Evaluate a supported .NET structured logging framework and file target or plugin. NLog is a candidate because it exposes the requested six levels. Its standard file target documents age, file count and per-file rotation. Require evidence for aggregate retained bytes across launches, idle expiry and oldest-first eviction. Keep the provider open until a maintained configuration passes. A file-count estimate alone cannot satisfy the budget. A shortfall goes back to the owner before changing the requirement. [NLog severity levels](https://nlog-project.org/documentation/v6.0.0/html/T_NLog_LogLevel.htm) · [NLog file target](https://github.com/NLog/NLog/wiki/File-target) · [Writer qualification](https://github.com/SapkaLabs/TeleVault/issues/76)

Exercise the real .NET writer on a framework-dependent Windows 11 candidate. Include the active file, queued writes and rotated files in peak measurements. For MVP qualification, use bounded, deterministic checks for TRACE, age/size limits, rotation, pressure and shutdown. Report the observed peak or overshoot, cleanup delay and flush time with test settings. The production-duration TRACE run and live UTC date rollover move to [post-MVP validation](../planning/staged-delivery.md#post-mvp-validation-work). The diagnostic behavior and retention settings remain product requirements. The earlier Rust/Log4j experiment provides historical comparison. [Prior measurements](https://github.com/SapkaLabs/TeleVault/blob/d0bb2cbb56c0645d61867198f3cb6a26d21acd3e/docs/research/windows-diagnostic-logging.md)

| Synthetic Windows check | Passing evidence |
| --- | --- |
| Thresholds and controls | Emit all six levels. Change the threshold from each interface with the service running and stopped. Reopen the application and check persistence. At FATAL only the fatal event qualifies. An invalid CLI value preserves the prior level. |
| Day, launch and version | Run twice on one day, perform a control-command handoff, restart the service, and cross a day boundary. Reconstruct an operation and its retry from the correct launches, service runs and build. |
| Age and budget independently | With scaled limits, test sparse logs over a gap longer than seven days and many rotations within one day. On restart or pressure, verify expired or oldest segments are removed, newly written evidence remains and archive and unrelated files survive. Record total footprint including the active segment. |
| Troubleshooting and privacy | Inject a safe synthetic retry, an unavailable archive and an interrupted move. From logs identify the last committed phase, outcome and recovery action. Verify synthetic canaries for each excluded data class are absent from every output at TRACE. |
| Failure and exit | Deny log writes, fill the queue, trigger a controlled fatal event and exercise graceful OS shutdown. Verify visible diagnostic degradation, bounded flush and recoverable archive state. |

Attach the package digest, framework/plugin versions and configuration, Windows version and sanitized outcomes to the one-account qualification prerequisite before live collection begins.
