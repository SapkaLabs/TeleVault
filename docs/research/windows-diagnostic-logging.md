# Windows diagnostic logging

**Select Rust `tracing` 0.1.44 and `tracing-subscriber` 0.3.23 for events and filtering. Qualify Apache Log4j Core 2.26.1 as the file writer.** Its built-in policies passed a Windows check for seven-day expiry and oldest-first byte retention across launches. The cost is a separate writer process. A GraalVM native executable is a portable packaging candidate. The check used a JVM. Working diagnostics are required before the first live collection. [Owner’s decision][owner] · [Apache native-image support][native]

## Events and live settings

Encode one UTF-8 JSON object per line in Rust. Give every event an opaque random `session_id` generated once per launch, including events from background tasks. Keep one diagnostics directory and naming pattern across launches so one writer can account for every segment. Use a private pipe to that writer. The desktop Settings and CLI update the same reloadable subscriber filter. Keep supported levels compiled in. [Structured events][tracing] · [JSON formatter][json] · [Reload API][reload]

Rust has five native levels. Emit semantic FATAL as native ERROR with reserved target `televault::fatal` and a structured `severity="FATAL"` field. For the FATAL-only setting, configure `Targets` with default OFF and that target at ERROR. For ERROR and more verbose settings, include ordinary errors and fatal events. The target makes the decision before formatting. Reserve its entire prefix for fatal call sites. [Target filtering][targets] · [Native levels][levels]

## File policy to qualify

Use one uncompressed, appending `RollingFile` at `diag/current.jsonl`, with `filePattern="diag/diag-%d{yyyy-MM-dd}{UTC}-%i.jsonl"`, `PatternLayout pattern="%m%n"` for already encoded records, and `fileIndex="nomax"`. Set the helper’s time zone to UTC before initialization (`-Duser.timezone=UTC` on the JVM). Call `RollingFileManager.rollover()` once before accepting events, so stale files are considered even if the active file is new or empty. While resident, cron runs at UTC midnight independently of writes. Expiry takes effect at the first cleanup after the age threshold, up to a day later on an idle resident, or at next launch after shutdown. [Cron initialization and timer][cron] · [Rollover and asynchronous actions][manager]

```xml
<Policies>
  <CronTriggeringPolicy schedule="0 0 0 * * ?"/>
  <SizeBasedTriggeringPolicy size="16000000"/>
</Policies>
<DefaultRolloverStrategy fileIndex="nomax">
  <Delete basePath="diag" maxDepth="1">
    <IfFileName glob="diag-*.jsonl">
      <IfAny>
        <IfLastModified age="P7D"/>
        <IfAccumulatedFileSize exceeds="1968000000"/>
      </IfAny>
    </IfFileName>
  </Delete>
</DefaultRolloverStrategy>
```

The age clock uses each closed segment’s last modification time. The default traversal visits newest first, so the byte predicate selects the oldest suffix of files once the total exceeds the allowance. The active file is outside the glob. The proposed decimal 2 GB budget reserves 32 MB for an active segment and rollover in progress. The 16 MB trigger can overshoot by a record, and deletion is asynchronous. Bound record size and measure peak directory bytes under sustained TRACE. Short same-day segments consume only their actual bytes. A fixed count times a segment limit can evict small files days early even when disk use is low. [Policy reference][rolling] · [Deletion order][delete] · [Size trigger][size]

## Candidate comparison

| Candidate | What its pinned source establishes |
| --- | --- |
| Rust `tracing-appender` 0.2.5 | UTC daily files. `max_log_files` prunes by count. A handful of expired files can survive a quiet week. [Builder][appender] |
| Rust `file-rotate` 0.8.0 | `AppendTimestamp::default(FileLimit::Age(Duration::weeks(1)))` compares a formatted local cutoff with the rotation suffix. Startup scans names. Rotation invokes deletion. Daily rollover checks local dates on write. A stale active file can acquire a fresh suffix on return. No aggregate-byte policy. [Timestamp logic][suffix] · [Open, rotate and write][file-rotate] |
| Rust `ftlog` 0.2.18 and `flexi_logger` 0.32.0 | `ftlog` supports daily UTC-offset rotation and `expire(Duration::days(7))`, checking mtime at construction and on subsequent write-triggered rotation. `flexi_logger`’s `KeepForDays(7)` also checks elapsed seconds against mtime, while `Age::Day` compares local calendar dates. Neither inspected configuration combines age with an aggregate byte cap. [ftlog writer][ftlog] · [flexi_logger cleaner][flex-clean] · [Day trigger][flex-day] |
| `tauri-plugin-tracing` 0.3.4 | `KeepAll`, `KeepOne`, and `KeepSome(n)` are count policies. Time-only cleanup runs at startup. Configuring maximum file size switches to a size/time roller with a backup count. Neither path expires by age. [Appender selection][tauri] |
| Netdata Rust journal writer 0.10.0 | Dedicated-root retention counts active bytes, expires by the newest entry in a file, and deletes oldest closed journals first. It runs at startup and exposes library maintenance for idle periods. It writes binary journals, uses head-to-tail duration for rotation, and needs additional scheduling for UTC midnight. [Policies][journal-config] · [Root retention][journal-retention] · [Startup][journal-start] |
| Native C++ logme 2.4.20 | `max-age`, `max-total-size` and `clean-on-start` work together on completed files. Runtime cleanup runs on segment completion. Its Windows daily boundary uses `localtime_s` and `mktime`, so this configuration alone leaves the UTC and idle requirements open. [File policy][logme] · [Clock source][logme-clock] |
| Apache Log4cxx 1.8.0 | The inspected C++ time policy supports date-based rolling, and `MaxBackupIndex` sets a count. We found no equivalent combined age and byte deletion action in this release. Log4j Core supplies that action. [Time policy][cxx-time] · [Backup limit][cxx-limit] |

## Windows evidence and remaining checks

On Windows with Microsoft OpenJDK 17.0.17 and Log4j 2.26.1, two successive processes each wrote five 79-byte JSON records. Using a 256-byte trigger and 768-byte archive budget, the second run retained 474 bytes comprising the first run’s last record and all five from the second. An eight-day-old matching file disappeared on startup. Another disappeared on a two-second test cron with no intervening event. An equally old unrelated file survived. The fixture backdated mtimes and accelerated cron. It exercised the appender directly.

Before live collection, run the packaged Rust-to-writer path on a non-UTC Windows host across UTC midnight and suspend/resume. Change Settings and CLI thresholds during the run, including FATAL-only. Force same-day rolls and abrupt restart, verify session IDs and complete JSON lines, then measure active plus closed bytes at peak TRACE load. Verify a locked segment or failed writer is visible to the operator and that the portable build performs the same cleanup.

[owner]: https://github.com/SapkaLabs/TeleVault/issues/75#issuecomment-7044190738
[tracing]: https://github.com/tokio-rs/tracing/blob/2d55f6faf9be83e7e4634129fb96813241aac2b8/tracing/src/lib.rs
[levels]: https://docs.rs/tracing/0.1.44/tracing/struct.Level.html
[json]: https://github.com/tokio-rs/tracing/blob/54ede4d5d85a536aed5485c5213011d9ec961935/tracing-subscriber/src/fmt/format/json.rs
[reload]: https://github.com/tokio-rs/tracing/blob/54ede4d5d85a536aed5485c5213011d9ec961935/tracing-subscriber/src/reload.rs
[targets]: https://github.com/tokio-rs/tracing/blob/54ede4d5d85a536aed5485c5213011d9ec961935/tracing-subscriber/src/filter/targets.rs
[native]: https://github.com/apache/logging-log4j2/blob/dd0f9d255e24e6bcc13bd2641407a409c0524803/src/site/antora/modules/ROOT/pages/graalvm.adoc
[rolling]: https://github.com/apache/logging-log4j2/blob/dd0f9d255e24e6bcc13bd2641407a409c0524803/src/site/antora/modules/ROOT/pages/manual/appenders/rolling-file.adoc
[cron]: https://github.com/apache/logging-log4j2/blob/dd0f9d255e24e6bcc13bd2641407a409c0524803/log4j-core/src/main/java/org/apache/logging/log4j/core/appender/rolling/CronTriggeringPolicy.java#L64-L91
[manager]: https://github.com/apache/logging-log4j2/blob/dd0f9d255e24e6bcc13bd2641407a409c0524803/log4j-core/src/main/java/org/apache/logging/log4j/core/appender/rolling/RollingFileManager.java#L642-L685
[delete]: https://github.com/apache/logging-log4j2/blob/dd0f9d255e24e6bcc13bd2641407a409c0524803/log4j-core/src/main/java/org/apache/logging/log4j/core/appender/rolling/action/DeleteAction.java#L197-L225
[size]: https://github.com/apache/logging-log4j2/blob/dd0f9d255e24e6bcc13bd2641407a409c0524803/log4j-core/src/main/java/org/apache/logging/log4j/core/appender/rolling/SizeBasedTriggeringPolicy.java
[appender]: https://github.com/tokio-rs/tracing/blob/53e14901f484a455d6edd59474ee87fd2f5f6e54/tracing-appender/src/rolling/builder.rs
[suffix]: https://github.com/kstrafe/file-rotate/blob/8ee371fd0e50d281e87d8a755aaeaa2c824f86b1/src/suffix.rs#L223-L299
[file-rotate]: https://github.com/kstrafe/file-rotate/blob/8ee371fd0e50d281e87d8a755aaeaa2c824f86b1/src/lib.rs#L404-L684
[ftlog]: https://github.com/nonconvextech/ftlog/blob/468797842e11fe34d99f5cc210d3523cd68113e2/src/appender/file.rs
[flex-clean]: https://github.com/emabee/flexi_logger/blob/e0809052d6140e60593eff2e8542b17468e2ff59/src/writers/file_log_writer/state/list_and_cleanup.rs#L95-L168
[flex-day]: https://github.com/emabee/flexi_logger/blob/e0809052d6140e60593eff2e8542b17468e2ff59/src/writers/file_log_writer/state.rs#L167-L180
[tauri]: https://github.com/fltsci/tauri-plugin-tracing/blob/c04cf4593abf1cad362277623292b283a47e30a1/src/lib.rs#L1333-L1398
[journal-config]: https://github.com/netdata/systemd-journal-sdk/blob/288efe015c450b0639292ea6e0677764a391337d/rust/src/crates/journal-log-writer/src/log/config.rs#L41-L108
[journal-retention]: https://github.com/netdata/systemd-journal-sdk/blob/288efe015c450b0639292ea6e0677764a391337d/rust/src/crates/journal-log-writer/src/log/root_retention.rs
[journal-start]: https://github.com/netdata/systemd-journal-sdk/blob/288efe015c450b0639292ea6e0677764a391337d/rust/src/crates/journal-log-writer/src/log/mod.rs#L367-L379
[cxx-time]: https://github.com/apache/logging-log4cxx/blob/b63993f82346e0db103ef7d210d95478e729cfc0/src/main/cpp/timebasedrollingpolicy.cpp
[cxx-limit]: https://github.com/apache/logging-log4cxx/blob/b63993f82346e0db103ef7d210d95478e729cfc0/src/main/cpp/rollingfileappender.cpp#L62-L103
[logme]: https://github.com/efmsoft/logme/blob/15ff61c6b53d1f6815890dd90c644657bc6f222f/docs/file_backend_lifecycle.md
[logme-clock]: https://github.com/efmsoft/logme/blob/15ff61c6b53d1f6815890dd90c644657bc6f222f/logme/source/File/FileTimeRotationPolicy.cpp#L5-L24
