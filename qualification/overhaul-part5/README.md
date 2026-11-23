# Part 5 Windows performance and closing checks

The Windows desktop qualification target is Windows 11 x64. The baseline is the last pre-overhaul Windows .NET MVP at `4d52b754072e29ccdaa759b868950f50eee047cf`. The initial comparison used the Part 4 integration at `825098e39ee65822896dc17008f9dc21645b6121`, followed by the Part 5 rerun on the new bench volume. [ADR 0009](../../docs/adr/0009-windows-only-mvp-desktop-qualification.md) describes the post-MVP platform and diagnostics work.

Builds, tests and measurements in this record ran on OPERON-BENCH. Windows 11 Pro 25H2 build 26200.9974 exposed two Intel Core i9-14900K cores, four logical processors and 8,588,820,480 bytes of RAM. The filesystem is NTFS on a 128 GiB Microsoft virtual SAS disk. The browser is Microsoft Edge 158.0.4370.33. The SDK was 11.0.100, the shared frameworks 11.0.0, and the reader was built with Node 24.12.0 and npm 11.6.2. The [build and component results](bench-build-and-component-results.json) include the pinned archive transfers, exact build configuration, runtime and dependency inventories, notice digests, per-test outcomes and initial benchmark observations.

## Compared packages

The final comparison on the added D: volume uses the original MVP and the Part 5 package at `5d51dc374ca9301dcaea0d4adaaa98f967509266`. The package source includes both the transport correction and the caught-up replay change. Subsequent PR revisions update the benchmark fixture and qualification record. The inventories record resolved libraries, redistributed notices and binary digests.

| D: package | ZIP bytes | SHA-256 |
| --- | ---: | --- |
| [MVP](d-volume/package-inventory-4d52b75.json) | 85,603,567 | `81fdd972fe8d4ac37fb53262ea0baabecea81ca4ac7cdd76902fceae82df716c` |
| [Part 5 overhaul](d-volume/package-inventory-5d51dc3.json) | 225,078,394 | `9f39762f83688bf0db83e25e0157c3295ee9b06d69b92a80b51f5d6c55324a9e` |
| [Part 5 ReadyToRun](d-volume/package-inventory-5d51dc3-r2r.json) | 341,439,854 | `e481e7aafb9df73af7073bdc5fe8e86530fd73f9f4d629d22e5e9f6e9dfbcfaa` |

The matched Part 5 ReadyToRun ZIP is 116,361,460 bytes (51.7%) larger than the default. [Source transfer and fixture digests](d-volume/source-fixture-hashes.json) · [Part 5 product DLL digests](d-volume/pins-5d51dc3.json)

The initial C: comparison and the earlier native warmups used the following package builds.

Each package is Release win-x64 and framework-dependent. ZIP sizes use the same uncompressed packaging method.

| Package | ZIP bytes | SHA-256 |
| --- | ---: | --- |
| MVP | 85,603,567 | `81fdd972fe8d4ac37fb53262ea0baabecea81ca4ac7cdd76902fceae82df716c` |
| Overhaul | 225,078,394 | `353a5f8651ff6430b942b7323ebb67e6b268cbe537e0b7096a6cb9b590ffb770` |
| Overhaul ReadyToRun | 341,387,194 | `7037112896395f17540f9350c853f04f720f68444601bb854891dc0f015cf34c` |

The initial ReadyToRun build has a managed native header and adds 116,308,800 ZIP bytes (51.7%) over the default overhaul package. The default stays framework-dependent without ReadyToRun. Native AOT was not run. EF Core's current precompilation is experimental and excludes dynamic query composition used in the archive reader. WTelegramClient's project documentation gives no Native AOT compatibility guarantee. [Microsoft EF Core precompilation limitations](https://learn.microsoft.com/ef/core/performance/nativeaot-and-precompiled-queries#limitations) · [WTelegramClient](https://github.com/wiz0u/WTelegramClient)

## Workloads

The owner approved 1 workspace, 2 synthetic Telegram accounts, 40 chats and 100,000 messages for the desktop workload, and 5 workspaces, 10 Telegram accounts, 1,000 chats and 10,000,000 messages for the scale workload. The [fixture](../../dotnet/qualification/ReaderBrowserFixture/BenchmarkArchive.cs) stages each schema with the same chat names, message bodies, source timestamps and search term distribution. The ordinary worker initializes the archive and the fixture seeds its history offline. The seed verifies foreign keys and the number of observations and search rows. Read operations use workspace 1 in each build. Other workspaces supply data volume and competing FTS rows. The [synthetic Telegram source](../../dotnet/qualification/ReaderBrowserFixture/BenchmarkSource.cs) provides deterministic capture and a small PNG. No external Telegram account or existing archive is involved.

The initial desktop seeds on C: took 11.3 and 31.7 seconds and occupied 32,903,168 and 50,679,808 bytes respectively. The new fixed D: volume is a 136,365,211,648-byte Microsoft virtual SAS disk with NTFS and GPT. It had 136,244,580,352 free bytes at initial inventory. Both 100,000-message and both 10,000,000-message seeds completed on D: with the same approved dimensions. The scale databases occupied 3,501,658,112 bytes for MVP and 5,530,734,592 bytes for Part 5 after checkpoint, just over 9.0 GB combined. The volume retained 113,047,384,064 bytes at metadata export. Seed times are setup observations and seeding overlapped. [D: disk](d-volume/D-disk.json) · [Machine inventory](d-volume/machine.json) · [Initial volumes](d-volume/disks-initial.json) · [Completed seeds](d-volume/seeds-completed.json)

At the resumed-run inventory, C: had 281,780,224 bytes free. Windows reported hibernation unavailable and the hibernation file was absent. The bench left the Windows power setting as found. Automatic approval blocked deletion of a separate NuGet HTTP cache, so that cleanup did not run. At metadata export C: reported 3,409,842,176 free bytes. [Power-state readout](d-volume/powercfg-a.txt) · [Approval result](d-volume/NuGet-http-cache-approval.txt) · [Volume status](d-volume/storage-at-metadata-export.json)

### Reproduce on the Windows bench

1. Prepare separate Release packages from the two pinned source revisions. Build the [reader fixture](../../dotnet/qualification/ReaderBrowserFixture/TeleVault.ReaderBrowserFixture.csproj) using the corresponding source and runtime. For the MVP snapshot, overlay the four benchmark source files, make its own `Program` partial and dispatch the `benchmark` command at the start of `Main` as in the current fixture. Compile that fixture with `MVP_BASELINE` and use the MVP package's product assemblies with it.
2. Run `dotnet <fixture.dll> benchmark prepare <packaged-reader-directory> <new-scratch-root> desktop` for each build. For the larger dataset use `scale`. Keep the two data roots private and on equivalent local NTFS storage. Reinitialize a fresh root before repeating a mutating scenario.
3. From the web checkout with the pinned Playwright dependency installed, run `node tests/dotnet/part5-benchmark.cjs <mvp|overhaul> <desktop|scale> <dotnet.exe> <fixture.dll> <packaged-reader-directory> <scratch-root> reads`. Use `full` in place of `reads` for synthetic capture, a paused reader and process-stop recovery. Save the JSON lines. The fixture exchanges synthetic browser proof via process pipes and omits it from the timing output.
4. Repeat the data path separately with `TELEVAULT_BENCH_SQL_LOG` set to a fresh scratch filename base. The instrumentation writes parameterized statement text, elapsed SQLite time and replay query row counts per process. Record SQL statement counts and startup and workload traces separately from uninstrumented timings.

## D: performance results

### Read sweep

Both revisions completed a read-only Edge sweep of both archive shapes against their package-pinned worker DLLs. These observations reflect fresh fixture processes on the same volume. They do not include native desktop startup. Five request measurements contribute to each median. [Four timed runs](d-volume/paired-fixture-reads.json)

| Metric | Desktop MVP | Desktop Part 5 | Scale MVP | Scale Part 5 |
| --- | ---: | ---: | ---: | ---: |
| Fixture worker ready | 323 ms | 8,006 ms | 503 ms | 1,787 ms |
| First usable page from fixture launch | 1,667 ms | 10,135 ms | 84,788 ms | 3,951 ms |
| Idle working set / private bytes | 68.76 / 22.07 MiB | 137.12 / 55.59 MiB | 74.32 / 26.86 MiB | 138.32 / 57.21 MiB |
| Conversation page, median | 15.6 ms | 7.8 ms | 42.9 ms | 11.2 ms |
| Scoped search, first request | 15.6 ms | 255.3 ms | 17,189.6 ms | 15,904.2 ms |
| Scoped search, median | 9.9 ms | 9.6 ms | 453.8 ms | 463.6 ms |

The scale MVP process had consumed 41,344 ms of CPU by the idle sample. The subsequent conversation reads took 42.1–45.9 ms. These observations distinguish initial page generation from subsequent bounded page reads. The managed allocation totals at the idle mark for MVP and Part 5 were 5.2 and 64.7 MB on desktop, and 9.1 and 66.0 MB at scale. The first-search and steady-state values vary substantially.

### Live capture, paused reader and forced stop

Both desktop runs completed synthetic capture with a concurrent independent account, stopped the measured worker during backfill, reopened the committed live message, and resumed the history job. The initial full scale runs reached the read phase, then timed out during synthetic capture setup. The process wrapper recorded exit 1 and no external deadline for either run. [Samples](d-volume/full-partial-samples.json) · [Exit and free-space observations](d-volume/measurement-status.jsonl)

| Metric | Desktop MVP | Desktop Part 5 |
| --- | ---: | ---: |
| Fixture worker ready / usable page | 357 / 1,506 ms | 1,198 / 2,547 ms |
| Idle working set / private bytes | 66.72 / 22.37 MiB | 134.78 / 55.59 MiB |
| Peak sampled working set during backfill | 110.61 MiB | 174.68 MiB |
| Live commit to browser display | 239–255 ms | 475–491 ms |
| Backfill admissions/s during second-account live capture | 38.49 | 92.87 |
| Conversation page / FTS search median | 14.7 / 9.3 ms | 10.4 / 11.5 ms |
| Forced stop to reader / resumed work | 774 / 1,380 ms | 3,072 / 3,380 ms |
| Working set at start/end of a paused reader | 89.51 / 111.05 MiB | 169.08 / 174.69 MiB |
| Paused reader durable cursor lag | 29 events | 14 events |

The commit-to-display range brackets the first observation of the database commit. The lag is a durable cursor delta and includes events accepted by transport buffering. The paired evidence on C: also includes application read-ahead from instrumented SQL.

The 10M fixture now finds the new capture chat by name because the first catalog page is already full. It releases its first synthetic update after both capture selections are applied and uses the same scale wait on launch and recovery. Both revisions completed a full sample with the final fixture and runner. Each measurement used a fresh scale seed and a prior reads warm-up. OS file-cache state was not controlled. [Run statuses and samples](d-volume/final-paired-fixture-sanitized.json) · [Final MVP fixture digests](d-volume/final-fixture-4d52b75-pins.json) · [Final Part 5 fixture digests](d-volume/final-fixture-5d51dc3-pins.json)

| Metric | Scale MVP | Scale Part 5 |
| --- | ---: | ---: |
| Fixture worker ready / usable page | 326 / 32,032 ms | 1,480 / 2,934 ms |
| Idle working set / private bytes | 70.00 / 24.58 MiB | 136.67 / 56.93 MiB |
| Peak sampled working set during backfill | 179.93 MiB | 175.09 MiB |
| Live commit to browser display | 176–192 ms | 473–489 ms |
| Backfill admissions/s during second-account live capture | 37.21 | 37.34 |
| Conversation page / FTS search median | 44.2 / 447.0 ms | 12.7 / 527.1 ms |
| Forced stop to reader / resumed work | 1,167 / 1,169 ms | 3,116 / 3,429 ms |
| Working set at start/end of a paused reader | 172.82 / 180.27 MiB | 164.14 / 175.09 MiB |
| Paused reader durable cursor lag | 23 events | 29 events |

Both matched scale rows reopened the retained live message, resumed history from 256 to 320 admissions and reached 4,096. The overall harness elapsed times were 501.234 s and 85.595 s. Those totals include setup, queries, capture, restart and teardown. The first Part 5 attempt with the final fixture timed out at Fixture B discovery. The read-only follow-up found zero published capture chats for that synthetic account. The fresh retry passed with the same fixture and runner. The earlier filter-only Part 5 pass is retained separately from the matched pair. [Failed discovery count](d-volume/failed-candidate-synthetic-count.json) · [Setup and rerun #109](https://github.com/SapkaLabs/TeleVault/issues/109)

Between opening and closing the paused reader, worker CPU was 2,953 / 1,156 ms on desktop and 12,609 / 1,594 ms at scale for MVP and Part 5 respectively. Managed allocation increased from 7,170,648 to 58,808,496 bytes on desktop and from 7,959,720 to 92,326,488 bytes at scale over those same windows. The worker used more memory at idle in both archive shapes. At scale its sampled capture peak stayed below the MVP peak even though the retained cursor lag grew by six events.

### Scale profiling

Separate instrumented runs recorded query counts and elapsed SQLite time against the same package DLLs. Capture includes only the initial worker. The baseline recovery worker logged 113,191 readable statements under its startup phase, which continued into resumed work. One truncated recovery line was excluded. The candidate stopped during Fixture B discovery before its capture phase, so scale application read-ahead lacks a matched measurement. Its uninstrumented durable cursor lag is reported above. [Grouped SQL](d-volume/scale-sql-summary.json) · [Instrumented statuses](d-volume/instrumented-status.jsonl) · [Samples](d-volume/scale-profile-samples.json)

| SQL phase | MVP statements | Part 5 statements | MVP / Part 5 summed SQLite time |
| --- | ---: | ---: | ---: |
| Initial startup through usable page | 936 | 200 | 27,828 / 46 ms |
| Idle replay | 56 | 67 | 0 / 33 ms |
| Conversation page | 296 | 80 | 189 / 20 ms |
| Scoped search | 1,369 | 1,371 | 3,290 / 3,039 ms |
| Capture | 5,767 | Not reached | 235 ms / not reached |

One roster statement through the MVP's `reader_current` view took 27,746 ms, accounting for almost all logged SQLite time in that startup phase. The Part 5 roster uses the indexed current-conversation projection. For scale search, both versions ran ten message FTS statements across five requests. Part 5 spent less traced SQLite time in that window, although its uninstrumented median was slower. The single pair and differing instrumentation leave the additional end-to-end search delay unattributed.

Both six-second EventPipe startup captures produced readable reports. The MVP report sampled SQLite stepping among its busiest frames. The Part 5 report had unresolved symbols for most samples. All three longer current-scale trace files failed parsing with `System.FormatException: Read past end of stream.` The bounded-read retries produced startup traces but timed out waiting for the first archived message. This limits scale CPU attribution after startup. The earlier paired desktop traces cover startup, capture and recovery. Raw trace and SQL files stayed on D:, which had about 73.5 GB free at export. [Trace inventory](d-volume/scale-eventpipe-status.jsonl) · [Bounded collectors](d-volume/scale-startup-bounded-status.jsonl) · [Parser results](d-volume/trace-parser-sanitized.json) · [Final bench status](d-volume/profile-final-facts.json)

### ReadyToRun comparison

Three desktop read pairs alternated order after a warm-up of each variant. The worker fixture loaded the corresponding exact D: build. The ReadyToRun build contains managed native headers in the checked Desktop, Worker, Web and Data assemblies. [Runs](d-volume/r2r-supplement-sanitized.json) · [Fixture digests](d-volume/r2r-fixture-pins.json) · [Managed native headers](d-volume/r2r-managed-native-headers.json)

| Pair | Worker ready, default / ReadyToRun | Usable page, default / ReadyToRun | Idle working set, default / ReadyToRun | Idle private bytes, default / ReadyToRun |
| --- | ---: | ---: | ---: | ---: |
| 1 | 1,256 / 1,124 ms | 2,623 / 2,456 ms | 135.09 / 127.10 MiB | 55.67 / 47.95 MiB |
| 2 | 2,144 / 2,710 ms | 3,657 / 4,146 ms | 136.69 / 127.48 MiB | 55.86 / 48.07 MiB |
| 3 | 1,685 / 1,216 ms | 3,052 / 2,481 ms | 136.93 / 126.64 MiB | 55.98 / 48.07 MiB |

ReadyToRun used less idle memory in all three pairs. Startup and first page were faster in two. The native stock timing and memory comparison remains open. The framework-dependent default is unchanged.

### Native package walkthrough

The comparative native launcher uses the disposable standard `TeleVaultQual` desktop. Its archive profiles and package staging are on D:. It is configured to redirect the disposable user's Windows LocalApplicationData folder during the series so the stock diagnostic writer uses D:, and to restore and recheck the previous setting on exit. The launcher and headless runner share an exclusive timing lock. [Windows known-folder redirection](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shsetknownfolderpath) · [Native follow-up #86](https://github.com/SapkaLabs/TeleVault/issues/86)

The owner-started native series ended in its storage preflight. `SHSetKnownFolderPath` returned `0x80070057` (invalid argument), and the launcher verified restoration of the previous LocalApplicationData path. No native sample started and no Edge result was recorded. The sanitized preflight marker remains on OPERON-BENCH with SHA-256 `96a81be4626cc2cc07821811e510650c7c7981e979f84d526435205ee637757f`. The failure is tracked with the native timing work in [#109](https://github.com/SapkaLabs/TeleVault/issues/109).

The owner approved one stock-package synthetic smoke for personal-use integration. Its disposable Windows profile may use the default diagnostic directory on C: after a free-space check. Package, archive and staging stay on D:. The original Windows release gates, live Telegram checks and further profiling stay open on their tickets. [#86](https://github.com/SapkaLabs/TeleVault/issues/86) · [#40](https://github.com/SapkaLabs/TeleVault/issues/40) · [#73](https://github.com/SapkaLabs/TeleVault/issues/73) · [#109](https://github.com/SapkaLabs/TeleVault/issues/109)

The one-shot launcher ended at disposable Edge data isolation on November 23, 2026 at 20:42:50 UTC. It recorded `UnauthorizedAccessException (0x80070005)`. The precise denied operation was outside the recorded detail. No retry was attempted. The 1,232-byte sanitized status marker is retained on OPERON-BENCH with SHA-256 `0d1cad4c0bf6403e0f61c74395e57ffd3b46c949a147a568660691e53eed1be6`. [Smoke record in #86](https://github.com/SapkaLabs/TeleVault/issues/86#issuecomment-7113530903)

| Approved smoke phase | Observed result |
| --- | --- |
| Disk and package preflight | Pass. The Windows 11 Pro x64 bench at build 26200.9974 had 1,596,792,832 bytes free on C: and 73,169,465,344 bytes on D:. Both cleared the launcher's 1 GiB floor. The launcher matched the ZIP and apphost digests and checked the default HTTP and HTTPS association to Edge. The planned disposable profile and archive were on D:, with diagnostics on C:. |
| Synthetic archive preparation | Pass. The launcher verified the seeded message and original metadata after the disposable restore. The staged 70-byte PNG had SHA-256 `a3ddde277d24c767cf92bc0c94b6af6a36652e760d3096aea896f111b356aafa`. The archive had zero Telegram registrations, login attempts or enabled sources. |
| Edge profile isolation | Failed in preflight with `0x80070005`. The launcher did not reach effective D: Edge path verification. |
| Stock launch, default Edge approval, first message and original | Not run. The stock executable never started. There were no browser reads, owner attestations or stock diagnostic writes. |
| Stop, loss of old tab access, Start, fresh tab and retained reads | Not run. The old origin and old grant were not exercised. No stock exit code or pending operator prompt was observed. |

### Private Windows package

The existing framework-dependent ZIP is `D:\TeleVault-Part5\packages\5d51dc3\TeleVault-win-x64-development.zip` on OPERON-BENCH. It is 225,078,394 bytes with SHA-256 `9f39762f83688bf0db83e25e0157c3295ee9b06d69b92a80b51f5d6c55324a9e`. The x64 Windows apphost has SHA-256 `9d360d887c0413da4cdf8c50c5c2adf723134382b8b6d6c09d27faccf2e37d1d`. This is the package considered for the private personal-use handoff. Public release remains open under [#41](https://github.com/SapkaLabs/TeleVault/issues/41).

On Windows 11 x64, check that the x64 `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` 11.0.0 runtimes are installed. Verify the ZIP with `Get-FileHash -Algorithm SHA256`, then extract all of it into a fresh program folder separate from the existing Telegram-Archive installation. Start `TeleVault.exe` as the intended Windows user. Wait for **Started**, then enter the default browser's approval code in the desktop window. To choose a new archive location at first launch, use `TeleVault.exe --archive-folder "<new directory with an existing local NTFS parent>"`. [Runtime guide](../../docs/implementation/dotnet11-development-build.md#run) · [Owner runbook](../../docs/implementation/windows-owner-runbook.md)

## Initial C: performance results

The paired desktop results use fresh worker processes, the same Edge version and equivalent 100,000-message archives. The main table uses the uninstrumented full run. Working set covers the worker process. The first page requires the last seeded message to render in Edge after the build's tab access flow. Native control-window timing is a separate stock-executable check. [Raw timings, memory and CPU samples](desktop/desktop-measurements.json) · [MVP binary pins](desktop/fixture-pins-baseline.json) · [Overhaul binary pins](desktop/fixture-pins-candidate.json)

| Metric | Desktop MVP | Desktop overhaul | Scale MVP | Scale overhaul |
| --- | ---: | ---: | ---: | ---: |
| Fixture worker ready | 287 ms | 1,474 ms | Not run | Not run |
| Launch to ready control window | Incomplete warmup | Incomplete warmup | Not run | Not run |
| Fixture launch to usable archive page | 791 ms | 3,164 ms | Not run | Not run |
| Idle working set / private bytes | 65.70 / 21.85 MiB | 136.57 / 56.43 MiB | Not run | Not run |
| Peak sampled working set during backfill | 115.87 MiB | 179.11 MiB | Not run | Not run |
| Live commit to browser display | 262–278 ms | 535–551 ms | Not run | Not run |
| Backfill admissions/s during second-account live capture | 36.14 | 37.84 | Not run | Not run |
| Conversation page median, five requests | 14.6 ms | 7.9 ms | Not run | Not run |
| FTS search median, five requests | 9.7 ms | 10.3 ms | Not run | Not run |
| Forced stop to reader / resumed work | 989 / 1,606 ms | 3,047 / 3,360 ms | Not run | Not run |
| Working set at start/end of a paused reader | 90.14 / 115.93 MiB | 167.30 / 177.85 MiB | Not run | Not run |
| Paused reader durable cursor lag | 29 events | 26 events | Not run | Not run |
| Peak notification read-ahead, separate SQL run | 5 events | 5 events | Not run | Not run |

The live commit interval brackets the first read-only SQLite observation of the row against the last one that did not see it. Edge supplied the visible-message time. The backfill run had an independent live commit on account B while account A advanced through 256 history messages before the forced stop. Both runs reopened the committed live message and advanced account A to 320, then reached 4,096 total history admissions. The paused reader's cursor lag measures durable events after its last consumed position, including bytes that the transport may have buffered.

The first read sweep measured worker readiness at 1,743 and 11,429 ms and first visible page at 2,243 and 13,060 ms. Full-run results were faster for both builds. In the separate initial readiness sample before opening Edge, the worker took 260.7 and 1,178.5 ms. Cold-start magnitudes vary across these observations. None establishes a guaranteed time.

| Regression observed | Interpretation and follow-up |
| --- | --- |
| Worker readiness, first page and recovery | Startup mounts SQLite, initializes EF Core's model, validates the migration ledger and resolves the local access foundation. The first page and restarted page also require the overhaul's new tab approval. The observations contain both effects. The collected stacks leave attribution to individual functions open. |
| Idle and backfill memory | The full-run allocated-byte samples at the idle mark were 5,299,232 and 64,784,848. The overhaul retains the EF Core model and uses scoped entity graphs during admission. These observations establish the increase, with heap attribution still open. |
| FTS search | Median search was 0.6 ms slower in the full run and 1.0 ms slower in the separate read sweep. Both use scoped SQLite FTS5. The sample count and first-search spread leave this difference unresolved. |
| Live commit to display | Both hosts poll the committed event log every 250 ms. The timings bracket one live commit per run. A separate paired measurement eliminated unnecessary idle replay queries. It did not remeasure live display latency. |

### Processor time, allocations and SQL

Both variants completed EventPipe collections for startup, concurrent backfill and forced-stop recovery using scratch-local `dotnet-trace` 10.0.750501. The startup collection goes from process launch to worker readiness. Paired instrumented Edge runs cover the usable page and capture. An initial diagnostic-pipe attempt produced no trace. All six subsequent collections completed. The sampled thread stacks include waits and unresolved symbols, so their percentages do not isolate CPU time per application method. Process counters give the observed CPU and allocation totals. From slow-reader open to close during the capture window, worker CPU was 4,000 ms for MVP and 2,516 ms for the overhaul. Managed allocation over that window was 7,571,840 and 83,642,472 bytes respectively. [Trace inventory](profiling/eventpipe.json) · [Startup stack summary](profiling/startup-candidate-topN.txt) · [Backfill stack summary](profiling/phase-candidate-concurrent-backfill-topN.txt) · [Recovery stack summary](profiling/phase-candidate-forced-stop-recovery-topN.txt) · [Processor and allocation samples](profiling/cpu-allocation.json)

| Instrumented full-run window | MVP statements | Overhaul statements |
| --- | ---: | ---: |
| Conversation page | 278 | 80 |
| FTS search | 493 | 501 |
| Concurrent capture | 5,067 | 5,731 |
| Total | 5,838 | 6,312 |

Statements are recorded within each phase from the actual SQLite connections. Counts include transaction control and concurrent replay, admission and maintenance statements. The conversation phase's lower count is consistent with the Part 3 change that fetches media for the whole bounded timeline page. The capture phase issued more statements with the scoped EF graph and durable work. [Grouped parameterized SQL](profiling/sql-by-phase.json) · [Statement and replay counts](profiling/sql-full-summary.jsonl) · [Part 3 operation comparison](../../docs/implementation/part3-archive-performance.md)

### Caught-up replay

The SQL trace showed an empty notification selection on each caught-up poll. Commit `eac6fc9` skips that selection once retention pruning and the cursor checks establish that the reader is caught up. Three paired observations held the archive, Edge, reader fixture, Web DLL and SQL instrumentation fixed and changed only the Data DLL. Every poll continued to read the stream and check retention age.

| Pair | Notification SELECTs before / after | All SQL statements before / after | CPU before / after | Managed bytes allocated before / after |
| --- | ---: | ---: | ---: | ---: |
| 1 | 7 / 0 | 105 / 112 | 906.25 / 781.25 ms | 4,125,224 / 4,347,184 |
| 2 | 8 / 0 | 122 / 113 | 937.50 / 718.75 ms | 4,814,456 / 5,314,976 |
| 3 | 8 / 0 | 121 / 114 | 750.00 / 671.88 ms | 5,924,088 / 5,371,288 |

Each SQL-instrumented idle window lasted about two seconds. Total SQL includes work outside the poll. Worker CPU fell in all three pairs and managed allocations varied. All samples were emitted before a synthetic history request held up fixture shutdown. Bench execution stopped the measured worker after each sample. The archived database digest matched before and after each run. The optimized source passed four focused replay tests and all 118 solution tests, including the updated transport and media cases. [Binary and archive digests, SQL shapes and individual test results](profiling/replay-and-tests.json)

Commit `e37b2af` releases the synthetic history wait before fixture disposal. The bench rebuilt both fixtures from the SHA-256-verified source snapshot `67B947EFE3B189315453C3CF67E39FEAD39B8C25F2A7F054629CAD537E6BADEE`. Two reads-mode smoke runs against the existing 100,000-message archives completed with exit code 0 and no stderr. The runner took 5.425 s for MVP and 9.154 s for overhaul. The respective fixture DLL digests were `9EE4F778DF42449EA14106953A1CD5E4D168B815D745519C68E8315AC0CDF737` and `067A20D8ECAEDD3F4E9694EA75F9C98172945662443DFC6A4642247AE7CA996D`. The overhaul kept the verified `30fa353` Web and `eac6fc9` Data assemblies. Both disposable database digests changed across the orderly shutdown. These smoke results verify fixture teardown separately from the paired SQL windows.

### Stock Windows and scale

In the isolated Sandbox, guest-local fixtures seeded successfully. The stock overhaul and ReadyToRun warmups reached the native readiness detector at 6,290 and 6,144 ms. The monitor did not obtain the browser approval code, and the MVP readiness detector timed out. No stock sample completed end to end, so these warmups give neither a paired native-start result nor a ReadyToRun memory comparison. [Native warmup details](desktop/native-warmups.json)

The scale dataset was initially held for local storage. C: had 287,703,040 bytes free at the end of a Windows suite, below TeleVault's 512 MiB media reserve. It recovered to about 590 MB after installer cleanup and fell back to 286,547,968 bytes at the teardown smoke. The owner added D: to resume with the approved scale and final stock build. [Capacity and rerun #109](https://github.com/SapkaLabs/TeleVault/issues/109)

## Windows walkthrough

### Exact Part 5 package

The bench passed all 82 Worker and all 36 Windows tests with test assemblies built from `5d51dc3` and the exact Release package product DLLs in the test directories. That includes the Web response after HTTP 413, the synthetic original-format matrix and a verified 24 MiB original. The package-pinned Edge fixture passed independent account and login challenges, discovery, PNG display/download and reader reopen. The stock executable diagnosed each missing .NET 11.0.0 shared framework separately with exit `0x80008096` and no profile created. [Named suite results](d-volume/closing-test-sanitized.json) · [Test DLL digests](d-volume/closing-pins.json) · [Edge result](d-volume/packaged-edge.tap) · [Stock runtime gate results](d-volume/component-gates.jsonl)

All nine bounded diagnostic probes passed with the exact Part 5 DLLs. They cover thresholds, startup, idle expiry, queue and drain, write denial/recovery, boundary rollover, capture and two restart retention passes. Production-duration validation remains under [#106](https://github.com/SapkaLabs/TeleVault/issues/106). [Diagnostic outcomes](d-volume/diagnostic-sanitized.json) · [Probe DLL digests](d-volume/diagnostic-probe-pins.json)

### Earlier closing runs

The pinned 825098e build passed 82 worker tests, 35 Windows tests and one packaged .NET Edge test. The eight cases that still launch the retired Rust fixture failed at startup with `spawnSync cargo ENOENT`. The overhaul archive has no Cargo manifest. [Replacement coverage #105](https://github.com/SapkaLabs/TeleVault/issues/105)

The [closing gate report](closing/closing-gates.txt) records 23 passing tests against DLLs matched to the shipped package. The stock executable identified each missing shared framework and exited with `0x80008096` before creating the disposable profile. SQLite 3.53.4 passed WAL, synchronous FULL, foreign keys and FTS5 readback. The scoped tests covered rollback and retry of the initial migration, refusal of a future schema without mutation and preservation of the saved checkpoint.

The subsequent suite with the expanded media and request-body probes passed all 82 worker tests and 32 of 36 Windows tests. Four media tests failed in fixture setup before the new MIME and body-limit assertions. The recorded free space at test completion is consistent with storage pressure. The fixture did not sample free bytes at the failed writes. [Named failures and available bytes](desktop/closing-and-storage.json) · [Rerun under #109](https://github.com/SapkaLabs/TeleVault/issues/109)

Reclaiming two Part 5 installer ZIPs restored space above the reserve. The retry passed 34 of 36 Windows tests and 82 of 82 worker tests. The original code returned 200 at 1,024 bytes and 413 at 1,025 bytes. The next valid timeline request on the same client failed with `ResponseEnded`. The media matrix had budgeted two passes over the original, while acquisition reads the bytes during download and verifies them both before and after publication. The Part 5 branch corrects the fixture's budget and advertises HTTP/1.1 connection close on an oversized-body rejection. Package qualification for the updated Web assembly is separate from the pinned pre-fix results. [Retry report](desktop/post-reclaim.json) · [Connection recovery #110](https://github.com/SapkaLabs/TeleVault/issues/110) · [HTTP/1.1 persistence rules](https://www.rfc-editor.org/rfc/rfc9112.html#name-persistence)

The rebuilt code at `30fa353` passed both focused tests and all 118 solution tests. The reader received the explicit connection-close header with HTTP 413 and then completed the next valid request on the same client. The media test verified the inline and attachment response policies and the complete 24 MiB original by digest. The exact Part 5 DLLs also passed those cases on D:. [Source and binary pins](profiling/implementation.json) · [Earlier test results](profiling/closure-tests.json)

Automatic approval review stopped a recursive scratch-cache cleanup before execution with `Rejected("approval required by policy, but AskForApproval::Granular.sandbox_approval is false")`. The bench did not attempt that cleanup again.

### Walkthrough outcomes

| Walkthrough | Current evidence | Outstanding |
| --- | --- | --- |
| 1. Open and connect | Pass on synthetic .NET and Edge fixtures for supported challenges, retry, browser reopen and independent accounts. Account tests covered cancelled attempts, failed revocation and pause across verified restart. | Stock clean-profile launch and authorized Telegram checks are separate. |
| 2. Discover and select | Pass on Edge for named scoped discovery and applied revisions. Policy tests passed stale revisions, reselection and fencing of in-flight pages. | Native package walkthrough and two-tab stale-edit case. |
| 3. Capture and browse | Pass on fixtures for scoped timeline/search/history/originals, repeated edits, conflicting/deletion evidence and checkpoint independence. | Complete eight-scenario desktop Edge run and full media checks. |
| 4. Follow commits and restart | Pass on components for durable replay, prune floor, grant revocation, atomic rollback and stale generations. Both desktop benchmark runs reopened a committed message and resumed the in-flight backfill after a forced process stop. | Full packaged transport and browser backoff cases. |
| 5. Interrupt storage | Pass on components for staged/published/unattached recovery, verified copy resume and interruption, pressure margin and fresh restore selection. | Physical volume pressure or detach, end-to-end owner recovery and package replacement. |
| 6. Apply access controls | Pass on application isolation and Windows DPAPI/loopback tests using exact Part 5 package DLLs. See the protocol and threat-model results below. | Final browser protocol qualification remains open. |
| 7. Desktop lifecycle | Pass on lifecycle tests for drain, stop/start, move and end-session handoff. Part 4 carries stock and synthetic native evidence on the constituent source. | Final-package native walkthrough needs its own record. |
| 8. Diagnostics | Pass on exact Part 5 package DLLs for all nine bounded probes. The earlier threshold probe passed on retry after an initial observation timeout tracked in [#107](https://github.com/SapkaLabs/TeleVault/issues/107). | Native diagnostic controls and orderly OS end-session remain part of the native walkthrough. Sustained TRACE and real UTC rollover follow [#106](https://github.com/SapkaLabs/TeleVault/issues/106). |

The [owner runbook](../../docs/implementation/windows-owner-runbook.md) covers normal use, storage and recovery. A qualified package and live-account results are release prerequisites.

The diagnostic package routes typed events through NLog 6.2.2 and Log4j 2.26.0 on IKVM with `RollingFileAppender` and `JsonTemplateLayout`. Production uses a 1,024-record queue, 16 MiB segments, a minutely UTC trigger, seven-day expiry and a 2,000,000,000-byte aggregate budget. The bounded cases scale segments to 4,096 B and the archive budget to 32,768 B, with a two-second trigger except when a case uses the production minute schedule. The burst dropped 78,957 records and drained in 308 ms. Write denial produced three health signals and one dropped record and then recovered. The retry admitted all 21 expected threshold records, with zero reported drops and a 23 ms drain. [Writer policy](../../dotnet/TeleVault.Desktop/Diagnostics/LogFilePolicy.cs) · [Diagnostic results](closing/diagnostic-results.json) · [Binary pins](closing/build-identity.json)

## Browser protocol and threat model

The owner accepted the [Part 4 merge](https://github.com/SapkaLabs/TeleVault/pull/102) with qualification limits. The approved packaged Windows handoff DLL denied the authenticated remote SMB client with Win32 5. Its comparator had succeeded. Automated approval review rejected the separate live-executable SMB check for possible cybersecurity risk before it returned a verdict. The remote result for the running executable is inconclusive. Part 5 retains that disposition.

The tested Part 4 source head `7c603b019c1fa00a24e2690ecb0dc8ee49f39d13` and integration commit `825098e` have the same Git tree `e7c8e2734935fb6b160228d629fdf42eb24c08a8`. The packages have different source-version metadata and digests. The gate rows distinguish Part 4 observations from checks repeated on the freshly built package.

| [Browser gate](../../docs/specs/local-access.md#browser-protocol-release-gates) | Result on the Part 5 candidate |
| --- | --- |
| 1. Launch and network | Not run on the Part 5 package in full. Part 4 passed dual loopback, proxy behavior, occupied-port refusal and retry. The owner accepted paired-listener failure evidence for the IPv6-unavailable case for the release. |
| 2. History and one-use proof | Pass on component proof, cancel, replay and expiry tests. Stock session restore and old-origin checks were not run on the updated code because the isolated native/browser warmup did not complete. |
| 3. IPC identity | Pass for same-owner first-instance recovery in the Windows tests. Prior approved Part 4 evidence covers DACL, second-user/elevation denial and packaged DLL remote denial. Live-executable SMB remains inconclusive due to the approval rejection. |
| 4. Transport and admission | Pass for the tested handler admission, live SSE cancellation, body limit and next-request recovery using exact Part 5 package DLLs. The remaining stock transport, deadline and response-admission matrix is tracked under [#86](https://github.com/SapkaLabs/TeleVault/issues/86). The original 413 regression is tracked in [#110](https://github.com/SapkaLabs/TeleVault/issues/110). |
| 5. Durable replay | Pass on component readback, prune and epoch tests, and forced restart in the paired packaged-DLL fixture. Stock browser retry and resnapshot were not repeated because native/browser qualification did not complete. |
| 6. Media and input controls | Pass for verified PNG display and download in the package-pinned Edge fixture, scoped ranges in Windows tests and grant caps in Worker tests. Exact Part 5 package DLLs passed the inline variants, attachment-only types and verified 24 MiB download. Full stock media and input qualification remains under [#86](https://github.com/SapkaLabs/TeleVault/issues/86). |

| [Threat-model check](../../docs/specs/windows-mvp-threat-model.md#7-verification-and-review) | Result |
| --- | --- |
| Bootstrap, session and IPC | See gates 1–6. The .NET suite passed phase, one-use, isolation and revocation controls. Full packaged transport and identity limits are recorded above. |
| DPAPI synthetic account authorization | Pass for protected byte round trips, scope/generation fencing, replacement failure and revoked-file removal in the Windows tests. Prior Part 4 verifies rejection across actual Windows users. |
| Private data, temporary files, paths, responses and diagnostics | Pass for private copy target rejection and scoped originals in components. The package-matched diagnostic writer excluded the synthetic TRACE canaries and recorded only allowed fields. Complete packaged path and response checks remain in the browser gates. |
| Active attachments and mislabeled media | Pass at the rebuilt HTTP boundary. The corrected format matrix verified attachment-only responses, `nosniff` and unchanged bytes for synthetic HTML, SVG and other unsupported types. Packaged browser execution isolation was not repeated. Part 4 observed attachment-only disposition on the earlier package. |
| Pause, disconnect, retry, crash and full disk | Pass on component account fencing, recovered progress and synthetic pressure reserve. Physical volume detach and full-disk interruption of a stock run were not run. The bench did not have a separate disposable volume. |
| Restore under a fresh owner | Pass for verified archive selection under a fresh profile and interrupted restore refusal at the component level. Fresh-owner authorization in the complete stock walkthrough was not run because package and native qualification remain open. |
| Independent adversarial design pass | Pass as design evidence from the threat-model review. Runtime evidence is recorded per check. |
| Server, remote and processor custody | Not run. The Windows release scope leaves these features under [#21](https://github.com/SapkaLabs/TeleVault/issues/21). |
| F01, forged/expired grant and fresh membership | Pass for local proof, scope, expiry and membership tests. Remote sign-in and workspace switching remain outside the local browser path. |
| F02, workspace isolation and stale grants | Pass for overlapping identities, scoped admission and membership revision fences. Grant administration UI is not delivered. |
| F03, scoped audit | Authorization rollback passed. A protected audit-read operation and its end-to-end checks remain under [#19](https://github.com/SapkaLabs/TeleVault/issues/19). |
| F04, revocation during work, stream, search and range | Pass for per-operation denied admission and active SSE closure. Packaged in-flight range and queued command cases still need final qualification. |
| F05, session/registration custody and fresh profile | See DPAPI and restore rows. Part 4 foreign-user results are component evidence. |
| F06, protected Windows activation | See gate 3. |
| F07, browser launch, restore and invalidation | See gates 1 and 2. |
| F08, switch workspace and retire the old grant | Not run. The Windows desktop browser is bound to one local workspace. Tests exercised subordinate account switch, synthetic foreign-workspace denial and grant revocation. |
| F09 and F10, Linux custody and handoff | Not run for Windows MVP. [#104](https://github.com/SapkaLabs/TeleVault/issues/104) |
| F11 and F12, macOS custody and handoff | Not run for Windows MVP. [#103](https://github.com/SapkaLabs/TeleVault/issues/103) |
| F13, OpenID Connect | Not run. The provider and its acceptance are deferred under [#19](https://github.com/SapkaLabs/TeleVault/issues/19). |

## Tickets open at the start of Part 1

| Ticket | Part 5 disposition |
| --- | --- |
| [#1 Decision map](https://github.com/SapkaLabs/TeleVault/issues/1) | Reviewed the current [baseline](../../docs/specs/baseline.md), [architecture](../../docs/specs/architecture.md) and [staged delivery](../../docs/planning/staged-delivery.md#final-overhaul-qualification). The ADRs and existing tracker items own the remaining choices. |
| [#14 Profiles and processors](https://github.com/SapkaLabs/TeleVault/issues/14) | The Media module defines later derivative and processor boundaries. Local original preservation passed component checks. Processing profiles, cancellation and remote execution are deferred. |
| [#15 Portable ownership](https://github.com/SapkaLabs/TeleVault/issues/15) | Local verified copy, interrupted copy and fresh selection passed components. Portable export/import format and independent recovery remain open. |
| [#19 Access and MCP](https://github.com/SapkaLabs/TeleVault/issues/19) | Scope, account grants, roles and revocation passed component checks. External sign-in, membership administration, protected audit read and MCP follow the later gate. |
| [#21 Keys and egress](https://github.com/SapkaLabs/TeleVault/issues/21) | Windows DPAPI and private paths passed the tested synthetic cases. Server keys, recovery custody and provider egress remain deferred. |
| [#22 Provider conformance](https://github.com/SapkaLabs/TeleVault/issues/22) | Local SQLite conformance passed the component suite. Distributed storage and remote backend selection remain open. |
| [#23 Rules and retention](https://github.com/SapkaLabs/TeleVault/issues/23) | Selected-chat capture, stale policy fences and retained originals passed synthetic checks. Ordered rules, re-evaluation and retirement policy remain open. |
| [#27 Support envelope](https://github.com/SapkaLabs/TeleVault/issues/27) | Windows 11 x64 only for the desktop MVP. The two other desktop hosts and service targets remain post-MVP. |
| [#40 One-account live](https://github.com/SapkaLabs/TeleVault/issues/40) | Not run. The owner can enter sign-in details directly on the bench after the synthetic Windows package gates pass. |
| [#41 Release package](https://github.com/SapkaLabs/TeleVault/issues/41) | Candidate digest and prerequisites recorded. Publication awaits qualification under #86, #40 and #73. |
| [#73 Two-account live](https://github.com/SapkaLabs/TeleVault/issues/73) | Not run. Both accounts require the owner-operated bench run after qualification of the synthetic Windows package. |
| [#86 Windows qualification](https://github.com/SapkaLabs/TeleVault/issues/86) | Current synthetic evidence and remaining gates are above. The Part 4 integration approval does not extend the scope of a release claim. |
| [#87 Headless deployment](https://github.com/SapkaLabs/TeleVault/issues/87) | The synthetic browser host and worker lifecycle tests ran without a desktop or display. Service packaging, remote authentication and supervised recovery remain deferred. |
| [#88 PostgreSQL and remote media](https://github.com/SapkaLabs/TeleVault/issues/88) | The provider seam and local contract suite are present. PostgreSQL migrations, remote originals and conformance runs are deferred. |

## Part 5 completion status

| Brief criterion | Evidence and remaining work |
| --- | --- |
| Each measurement in step 2 has an MVP value and an overhaul value under the same conditions. | Partial. D: has paired desktop and scale worker measurements. Native control-window readiness for both archive shapes and matched scale application read-ahead remain open. The comparative native launcher failed storage preflight before taking samples. [#109](https://github.com/SapkaLabs/TeleVault/issues/109) · [#86](https://github.com/SapkaLabs/TeleVault/issues/86) |
| Each measurement that got worse has a fix or a stated reason. | Partial. The tables record observed regressions and profiling limits. Three paired measurements verify that the caught-up replay fix removes one SQL selection per poll. Missing trace symbols, incomplete long scale traces and one live commit per run leave some end-to-end attribution open. [Repeat samples and attribution #109](https://github.com/SapkaLabs/TeleVault/issues/109) |
| Each closing check has a result, and each failed check has a ticket. | The tables record observed passes, failures and checks still unrun. The sole owner-approved stock smoke ended in Edge isolation preflight and provides no stock workflow result. [#86](https://github.com/SapkaLabs/TeleVault/issues/86) tracks it. Other known failures remain in [#105](https://github.com/SapkaLabs/TeleVault/issues/105), [#107](https://github.com/SapkaLabs/TeleVault/issues/107), [#109](https://github.com/SapkaLabs/TeleVault/issues/109) and [#110](https://github.com/SapkaLabs/TeleVault/issues/110). Formal Windows and live-account qualification remain open under [#86](https://github.com/SapkaLabs/TeleVault/issues/86), [#40](https://github.com/SapkaLabs/TeleVault/issues/40) and [#73](https://github.com/SapkaLabs/TeleVault/issues/73). Personal-use integration remains pending the stock smoke result. |
