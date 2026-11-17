# Windows Grammers tooling prerequisite

Status: completed prerequisite evidence on **2026-11-17** for [Prepare Windows tooling and required skills for the Grammers experiment](https://github.com/SapkaLabs/TeleVault/issues/26). This is a throwaway build smoke, not a TeleVault application or the protected-session/checkpoint experiment.

The [source research](https://github.com/SapkaLabs/TeleVault/blob/de28326f1b6eca4253380c1d395930755ed32506/docs/research/wayfinder-windows-grammers-prerequisites.md) established the official toolchain and exact missing-skill provenance. This artifact adds actual installation, native linking, dependency resolution and frozen-build evidence.

## Observed result

| Check | Actual result |
| --- | --- |
| Required skills | All three original texts restored from cursor/plugins commit 99743e9c151c8537cbbf1f98bb38f34ef3368453, read, and verified against the repository's original registry hashes. LF-to-CRLF only, UTF-8 without BOM. |
| Compiler | Rust 1.100.0 (0ef1bc386 2026-11-09), Cargo 1.100.0 (3acc79c0c 2026-11-05), LLVM 23.1.5, target x86_64-pc-windows-msvc. |
| Native environment | Windows 11 Pro 10.0.26300 x64; installed MSVC toolset 14.51.36231, SDK 10.0.26100.0. |
| Native link/run | Rust 2024 executable linked with the existing x64 linker and -l crypt32, exited 0 and printed “synthetic native link smoke”. No DPAPI function was called. |
| Actual Grammers build | All eight relevant Grammers library crates from revision e61cf8585e1e9969ab81eda9fb4725a1500e2d86 built; the synthetic program printed “Synthetic tooling smoke: grammers_client::client::client::Client” and exited 0. |
| Frozen verification | The published verify-frozen.cmd source ran successfully from this artifact directory with populated isolated caches, CARGO_NET_OFFLINE=true and cargo build --frozen. |
| Graph | Saved lock has 111 entries including the harness and non-Windows resolution entries. Windows-filtered metadata has the harness plus 82 dependencies. |
| Feature boundary | grammers-session has no enabled features: no optional SQLite/libSQL dependency in the filtered graph. Client defaults are disabled. |
| License evidence | Metadata and hashes cover every filtered dependency; all 82 have discovered LICENSE/NOTICE-equivalent files retained in the isolated evidence directory (164 records). This is provenance, not a legal completeness/compatibility verdict. |

The research recommendation is now an observed successful build on this host. It does not establish Grammers' minimum supported Rust version, every feature combination, other Windows hosts or production release compatibility.

## Isolated local setup

The retained task root is %LOCALAPPDATA%\TeleVaultPlanning\grammers-26. The cargo, rustup and target directories, official installer/checksum/dated channel manifest, raw metadata/feature output, build logs and copied license evidence live below it. No machine/user PATH, system SDK, shell profile or host-security setting was changed. Environment settings apply only inside task processes. Tools and caches are local prerequisites, not committed artifacts or a deployment.

The official rustup-init 1.29.3 executable matched both its downloaded official checksum and the pinned research SHA-256 38027d51d69a5d05493627a0634dbea52d6cd793c8f072d2373d3f4163eec7db. It was invoked with --no-modify-path --profile minimal --default-toolchain none, followed by installation of 1.100.0-x86_64-pc-windows-msvc. Toolchain defaults are confined to the custom RUSTUP_HOME.

The skill installer staged the three pinned directories. Raw hashes were checked before CRLF restoration into their registry locations under C:/Users/Bonda/.agents/skills. Each installed directory retains the upstream MIT notice and RESTORATION.json. [Skill restoration evidence](skill-restoration.json) records exact paths, revision, hashes and transformation; no replacement skill was invented. These files were explicitly read for this work and are available to subsequent sessions.

## Reproduce the smoke

With this machine's isolated toolchain/cache retained, from PowerShell:

```powershell
& ./docs/prototypes/grammers-prerequisites/verify-frozen.cmd "$env:LOCALAPPDATA/TeleVaultPlanning/grammers-26"
if ($LASTEXITCODE -ne 0) { throw "Tooling smoke failed" }
```

The [script](verify-frozen.cmd) scopes environment changes with setlocal, selects the observed VS/SDK, prints actual versions, links/runs [the native smoke](native-link-smoke.rs), then builds/runs [the Grammers smoke](src/main.rs) from the retained [manifest](Cargo.toml) and [lock](Cargo.lock). Sources contain no network/client connection, session import or credentials.

For a fresh machine/cache, first follow the pinned source research's isolated toolchain setup and select the available, validated VS/SDK. Set task-local CARGO_HOME/RUSTUP_HOME/CARGO_TARGET_DIR and populate the cache from this artifact directory using:

```text
cargo +1.100.0-x86_64-pc-windows-msvc fetch --locked --target x86_64-pc-windows-msvc
```

Do **not** run generate-lockfile when reproducing this evidence; that would replace the captured graph with a new resolution. Fetch needs network; subsequent frozen builds use the cache. Frozen mode is not an OS network sandbox for arbitrary build scripts. This artifact is source plus reproducibility instructions, not a vendored offline distribution. Bit-for-bit binary reproducibility has not been established.

The existing VS environment initially emitted a missing vswhere.exe diagnostic despite selecting the intended tools and successfully linking. Adding the existing Visual Studio Installer directory to task-local PATH removed that diagnostic. An early wrapper run failed after compilation because its command file was edited while executing; the final immutable-on-execution script was rerun successfully. The committed recipe and evidence correspond to that successful final run.

## Retained evidence and limits

- [Execution evidence](evidence.json): actual versions, outputs, exit statuses, installer/lock/binary hashes. Binary hashes identify local outputs, not a cross-path reproducibility claim.
- [Dependency provenance](dependency-provenance.json): source IDs/revisions, registry checksums, manifest hashes, selected features, license metadata and actual license/notice file hashes. Complete downloaded sources remain in the isolated Cargo cache. Copied license files are also retained under the task root's license-evidence/name-version directories; they are not redistributed by this artifact.
- [Harness license](LICENSE): original synthetic smoke code is MIT. Dependencies retain their own terms. No Telegram-Archive source/tests/assets were adapted or executed.

The four direct Grammers dependencies use the same full Git revision; their path dependencies resolve to that source. Seven library crates are 0.12.0 and TL parser is 2.0.0. Compatible-range transitive crates were resolved once on the recorded date; the lock captures that result. The 82-dependency target inventory does not pretend that unused target-specific lock entries were downloaded, built or license-reviewed.

No actual Session implementation, DPAPI protection/recovery, durable intake/checkpoint, login/cancellation behavior, media resumption or Telegram network connection was tested. The smoke names a public Client type without constructing a client. Those remain the questions of [Prototype Grammers protected session and checkpoint seams](https://github.com/SapkaLabs/TeleVault/issues/24). Later harness changes that enable more features or add runtime/Windows-binding dependencies require an updated lock, feature and license inventory.

This prerequisite removes a tooling/workflow blocker. It does not change product scope, waive browser/security gates or resolve the Grammers design. No PR, merge, production implementation or external Telegram-Archive installation change occurred.
