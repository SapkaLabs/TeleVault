# Windows prerequisites for the Grammers experiment

Researched **2026-11-17** for [task #26](https://github.com/SapkaLabs/TeleVault/issues/26), enabling [prototype #24](https://github.com/SapkaLabs/TeleVault/issues/24). Publication base: `718b6563127f6d866c7c641b8cd229a75a34ec90`. This is prerequisite research, not resolution of either ticket or a successful build.

## Findings and evidence boundaries

Use an isolated official **Rust 1.100.0 / x86_64-pc-windows-msvc** toolchain as the practical first build candidate. Grammers declares edition **2024**, but no package `rust-version` in the inspected workspace manifests. Edition support alone does not establish its MSRV. The exact missing principle skills have been recovered as authoritative public source references: all three registry hashes reproduce from the pinned upstream files by LF-to-CRLF conversion alone. Installation and subsequent use remain work for the parent session.

**Observed here:** current issue bodies, public source/manifests/packages, registry and narrowly scoped skill-install metadata, raw-byte hashes, and documentation. **Inherited host evidence:** the read-only discovery recorded in #26: Windows 11 Pro 10.0.26300 x64; no Rust tools on PATH or conventional `.cargo`/`.rustup` directories; VS Community 2026 **18.11.4**, toolset **14.51.36231**, compiler **19.51.36263**, linker **14.51.36263.0**; Windows SDKs **10.0.22621.0** and **10.0.26100.0**, including x64 DPAPI headers/libraries. Only the relevant VsDevCmd argument parser was additionally read here, not the whole host inventory.

**Not performed:** installation, Cargo resolution/fetch/build, native execution, DPAPI calls, Telegram login, session import, production implementation, host-security changes, deployment, or changes to the external Telegram-Archive installation. Public crate archives were inspected in memory; they were not installed or cached for the future experiment. No upstream source is vendored by this report.

## Grammers source, compiler and target

The local capability report was absent. Its [published immutable copy](https://github.com/SapkaLabs/TeleVault/blob/d21bcbd286d83e7cdf5f45b4ac5ec0ad7d431dfb/docs/research/wayfinder-telegram-capabilities.md) supplied the full authoritative source URL: [Lonami/grammers commit e61cf8585e1e9969ab81eda9fb4725a1500e2d86][g-commit]. The downloaded [grammers-client 0.12.0 package][g-package] independently matched SHA-256 `0d72e6a294d409c22c860d442bc78894507c0ad066733acc27c5d23fed8ef9bb`; its `.cargo_vcs_info.json` identifies that same commit and `path_in_vcs = grammers-client`. Registry publication date is **2026-11-08**, not a claim that 0.12.0 remains the newest release. [Registry version record][g-registry].

| Question | Established fact / limit |
|---|---|
| Declared edition | All nine member manifests say `edition = "2024"`; root workspace uses `resolver = "2"`. [Root][g-root], [source tree][g-tree]. |
| Declared MSRV | No `rust-version` in the root or nine member manifests. Client and session registry metadata also return `rust_version: null`. No rust-toolchain file or CI YAML was found in the inspected recursive tree. This is not an upstream minimum-version guarantee. |
| Edition floor | Rust 2024 was released with **1.85.0**, on **2025-02-20**. This is a language-edition floor, not the practical Grammers floor. [Edition guide][edition]. |
| Dependency floor evidence | Mandatory crypto dependency `aes = "0.9.4"` has published `rust_version = "1.89"`; `getrandom 0.4.3` and `tokio 1.54.1` declare 1.85. These already rule out treating 1.85 as sufficient for the inspected dependency baseline. They do not establish the highest requirement of a fully resolved graph. [AES][aes], [getrandom][getrandom], [Tokio][tokio]. |
| Practical version recommendation | **1.100.0**, released **2026-11-12**, was the official stable release observed on the research date. Pin the version, not the moving `stable` alias. [Release][rust-release], [dated distribution manifest][rust-dist]. |
| Host and target | **x86_64-pc-windows-msvc** is a Rust tier-1 target with host tools. It matches the inherited x64 Windows host and installed Visual Studio ABI. Rust's target support is not a Grammers-on-this-host test result. [Platform support][rust-platform], [MSVC requirements][rust-msvc]. |

The dated Rust manifest marks rustc, cargo and rust-std available for this target. It reports rustc **1.100.0 (0ef1bc386 2026-11-09)**; the Cargo package field is **0.101.0 (3acc79c0c 2026-11-05)**. These are distribution metadata, not locally executed version output. Record actual `rustc -Vv` and `cargo -Vv` after installation rather than copying an expected CLI version from this report. [Distribution manifest][rust-dist].

## Native dependencies and feature choice

**Recommended minimal experiment:** use the actual client/session/mtsender/TL crates from the pinned Git revision, with session defaults disabled. A custom `Session` implementation does not require `SqliteSession`. Both client and mtsender already disable their session dependency's defaults; a direct session dependency must do so too, because Cargo features can be unified. Client's only default feature is `fs`; disable it unless the experiment needs it. Avoid `--all-features` and upstream login examples as a tooling smoke test. [Client manifest][g-client], [session manifest][g-session], [sender manifest][g-sender].

- MSVC needs the native linker, CRT and SDK libraries. Use the existing x64 VS developer environment, explicitly selecting SDK **10.0.26100.0** and toolset **14.51.36231**. No new VS workload, MinGW, WSL, OpenSSL or LLVM installation is justified by the minimal graph inspected here. This is a scoped source inference, pending actual dependency resolution and linking. [Rust Windows installation][rust-windows], [Microsoft command-line environment][vs-env].
- Grammers crypto directly uses Rust crypto crates, with no direct OpenSSL dependency. MTProto's `flate2 = "1.1.11"` uses its default Rust/miniz backend; enabling a C zlib backend elsewhere could change that. `getrandom 0.4.3`'s Windows implementation imports `ProcessPrng` from `bcryptprimitives` with `raw-dylib`. OS APIs still participate even when no third-party C library is required. [Crypto manifest][g-crypto], [MTProto manifest][g-mtproto], [flate2 package][flate-package], [getrandom package][random-package].
- TL generation is an upstream Rust `build.rs`, using `grammers-tl-gen` and `grammers-tl-parser` against bundled TL files. It does not invoke a separate Telegram compiler in the inspected script. [Generator build script][g-build].
- **If SQLite is deliberately enabled:** session defaults activate `libsql = "0.10.0"`, `default-features = false`, feature `core`. The inspected 0.10.0 packages chain through `libsql-sys` to `libsql-ffi`; the latter builds bundled C with `cc`. It declares `bindgen` and `cmake` build dependencies, but its ordinary path copies pregenerated bindings; `LIBSQL_DEV` triggers regeneration and `multiple-ciphers` triggers the separate CMake path. Therefore those dependency names alone do not prove that normal core use requires an installed libclang or cmake executable. The copy helper attempts `cp` and has a Rust filesystem fallback. Windows/MSVC compatibility of this path was not tested. Do not enable it accidentally or promise that the existing compiler alone suffices. [libSQL package][libsql-package], [libsql-sys package][libsql-sys-package], [pinned libsql-ffi build script][libsql-build].
- **DPAPI belongs to the later harness**, not to Grammers itself. Microsoft documents `dpapi.h`, `Crypt32.lib` and `Crypt32.dll`; `CryptProtectData` normally protects for the calling user's logon context. The later current-user test must omit `CRYPTPROTECT_LOCAL_MACHINE`, use synthetic bytes, and validate the actual round trip separately. Finding headers/libraries or linking an executable is not DPAPI behavior evidence. [Microsoft DPAPI contract][dpapi].

## What source/version/license pinning does and does not cover

The [root workspace][g-root] patches Grammers crates to sibling paths. At this commit, seven library crates are **0.12.0**, the TL parser is **2.0.0**, and the separate `grammers` application is **0.1.0**. Do not pin every workspace member to 0.12.0 by assumption. A Git dependency at the full revision keeps its sibling Grammers path dependencies at that source snapshot; verify their resolved source IDs in Cargo metadata.

Most dependency strings are compatible ranges, not exact pins: `tokio = "1.54.1"`, `aes = "0.9.4"`, `serde_with = "3"`, etc. A Git revision fixes manifests and source, not future crates.io resolution. The root [`.gitignore`][g-ignore] ignores Cargo.lock, and the [pinned tree][g-tree] contains no Cargo.lock. [Cargo version and Git-dependency rules][cargo-deps].

**Package distinction:** the verified client `.crate` archive does include a **59,572-byte** Cargo.lock, SHA-256 **`aa06897ce4256e2d3bad456176af8f4454e49237cd436979401b8884855b1b44`**. Its session entry has only TL-types and tracing dependencies, not the optional SQLite graph. This is useful release-time evidence; it is neither a Git-workspace lock nor a lock automatically adopted by a new consuming harness. The standalone harness must resolve and retain its own Cargo.lock. No such lock was generated here. [Client package][g-package], [Cargo lockfile semantics][cargo-lock].

Grammers declares **MIT OR Apache-2.0** and includes both license texts. Preserve the selected license/copyright and any required notices when incorporating it; TeleVault's MIT license does not replace dependency terms. [MIT text][g-mit], [Apache text][g-apache]. Observed dependency metadata includes Tokio/libSQL MIT, Jiff Unlicense OR MIT, and AES/getrandom/flate2 MIT OR Apache-2.0. These examples are not a complete transitive license inventory. Cargo.lock records versions/source/checksums, not all license obligations. After resolution, retain package source URL, version/revision, checksum, enabled features, `license`/`license_file`, and actual LICENSE/NOTICE files for the resolved target graph. `cargo metadata` supplies fields but does not prove legal completeness. [Jiff registry][jiff], [Cargo metadata][cargo-metadata].

## Proposed isolated setup and compile/link procedure — not executed

Use a new task directory outside this shared checkout, for example `%TEMP%\televault-grammers-26`. Keep `CARGO_HOME`, `RUSTUP_HOME`, build outputs and process PATH inside that task shell. Close the shell to discard its environment; do not edit machine/user PATH, shell profiles, registry or security policy. Rustup documents custom homes, `--no-modify-path`, minimal profiles and installation with no default toolchain. [Custom homes][rust-install], [official installers/options][rust-other].

The observed official rustup release manifest says **1.29.3**. Its versioned Windows bootstrap checksum is **`38027d51d69a5d05493627a0634dbea52d6cd793c8f072d2373d3f4163eec7db`**. The checksum was fetched; the executable was not downloaded or run. Verify downloaded bytes against the [official checksum][rustup-checksum] before execution; retain the installer version/hash and dated Rust manifest as evidence. [Rustup release manifest][rustup-release].

The following is a recipe for the next authorized prerequisite session, **not commands executed in this research**. In a fresh `cmd.exe /d` task shell, choose a new task directory and check every command's exit status. Stop if rustup requests unrelated VS installation or elevation.

```bat
set "TV_TASK=%TEMP%\televault-grammers-26"
mkdir "%TV_TASK%"
set "CARGO_HOME=%TV_TASK%\cargo"
set "RUSTUP_HOME=%TV_TASK%\rustup"
set "CARGO_TARGET_DIR=%TV_TASK%\target"

rem Download and verify the pinned official installer before this invocation.
"%TV_TASK%\rustup-init.exe" -y --no-modify-path --profile minimal --default-host x86_64-pc-windows-msvc --default-toolchain none
set "PATH=%CARGO_HOME%\bin;%PATH%"
rustup toolchain install 1.100.0-x86_64-pc-windows-msvc --profile minimal

call "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64 -vcvars_ver=14.51.36231 -winsdk=10.0.26100.0
rustc +1.100.0-x86_64-pc-windows-msvc -Vv
cargo +1.100.0-x86_64-pc-windows-msvc -Vv
where link.exe
where cl.exe
```

The installer URL is `https://static.rust-lang.org/rustup/archive/1.29.3/x86_64-pc-windows-msvc/rustup-init.exe`. The installed VsDevCmd parser recognizes `-arch`, `-host_arch`, `-vcvars_ver` and `-winsdk`; successful selection remains to be verified by recording `VCToolsVersion`, `WindowsSDKVersion`, and the resolved compiler/linker. Avoid an ambient `link.exe` from another toolchain.

For the initial Rust/native link smoke, save the independent source `fn main() { println!("synthetic native link smoke"); }` as `%TV_TASK%\native-link-smoke.rs` in that later session, then:

```bat
rustc +1.100.0-x86_64-pc-windows-msvc --edition 2024 --target x86_64-pc-windows-msvc -C linker="C:\Program Files\Microsoft Visual Studio\18\Community\VC\Tools\MSVC\14.51.36231\bin\Hostx64\x64\link.exe" -l crypt32 "%TV_TASK%\native-link-smoke.rs" -o "%TV_TASK%\native-link-smoke.exe"
"%TV_TASK%\native-link-smoke.exe"
```

This requests a native executable and SDK Crypt32 library, but does **not** exercise a DPAPI symbol or prove encryption. Capture command, exit status, binary existence and output. `cargo check` alone is insufficient to establish native executable linking.

After restoring and reading the required skills, the later session can prepare a standalone synthetic harness. Its manifest should explicitly choose features and use the **same full Git revision** for each direct Grammers dependency, for example:

```toml
[dependencies]
grammers-client = { git = "https://codeberg.org/Lonami/grammers.git", rev = "e61cf8585e1e9969ab81eda9fb4725a1500e2d86", default-features = false }
grammers-session = { git = "https://codeberg.org/Lonami/grammers.git", rev = "e61cf8585e1e9969ab81eda9fb4725a1500e2d86", default-features = false }
grammers-mtsender = { git = "https://codeberg.org/Lonami/grammers.git", rev = "e61cf8585e1e9969ab81eda9fb4725a1500e2d86" }
grammers-tl-types = { git = "https://codeberg.org/Lonami/grammers.git", rev = "e61cf8585e1e9969ab81eda9fb4725a1500e2d86" }
```

This is a dependency fragment, not a complete or tested harness. Add only its actually required runtime/Windows bindings, pin them, and define the intended binary target. From the new harness directory, in the same configured task shell:

```bat
cargo +1.100.0-x86_64-pc-windows-msvc generate-lockfile
cargo +1.100.0-x86_64-pc-windows-msvc fetch --locked --target x86_64-pc-windows-msvc
cargo +1.100.0-x86_64-pc-windows-msvc metadata --locked --offline --format-version 1 --filter-platform x86_64-pc-windows-msvc > dependency-metadata.json
cargo +1.100.0-x86_64-pc-windows-msvc tree --locked --offline --target x86_64-pc-windows-msvc -e features > dependency-features.txt
cargo +1.100.0-x86_64-pc-windows-msvc build --frozen --target x86_64-pc-windows-msvc --bins
```

The first resolution is networked and date-dependent. Review and retain its lockfile and provenance before calling subsequent builds reproducible. `fetch --locked` requires that lock; `--frozen` combines locked and offline behavior. The command does not make an unpopulated cache usable offline or disable networking in arbitrary build scripts/programs. A pinned toolchain, lock, feature graph and native environment make the recipe repeatable; bit-for-bit binary identity has not been established. Reuse the captured lock/cache (or separately prepared vendored sources), not a fresh unconstrained resolution. [Fetch][cargo-fetch], [build flags][cargo-build].

## Exact missing-skill provenance

The [local registry](../planning/installed-skills.json), verified **2026-11-10**, contains exactly the three SHA-256 values supplied in the research brief. Their recorded destinations are `C:/Users/Bonda/.agents/skills/<skill-name>/SKILL.md`. Rechecking skill frontmatter under `.agents/skills`, `.codex/skills/.system` and `.codex/plugins/cache` found no exact matches.

The narrowly read `.agents/.skill-lock.json` has no entries for these three names; nearby research/domain/Wayfinder entries identify `mattpocock/skills` but do not establish provenance for the missing skills. The `.agents/fleet-skill-sync.json` inventory dated **2026-11-14** also omits them. The named skill backup directories contained no matching paths. This does not establish why or when they disappeared. No account/session/token files or broad private-home search were used.

Public exact-name searches supplied leads. Current [michael-denyer/pstack-claude at a12b04786023e762f12f5de7bb5fafb8c23f8c36](https://github.com/michael-denyer/pstack-claude/tree/a12b04786023e762f12f5de7bb5fafb8c23f8c36) had altered bytes; [backnotprop/pstack at 059190ea76d062acc19b9d733e9096d7be35081c](https://github.com/backnotprop/pstack/tree/059190ea76d062acc19b9d733e9096d7be35081c) identifies itself as an upstream mirror. Its commit history led to the original **cursor/plugins**, whose [pstack README][skills-readme] identifies the author and whose [pstack license][skills-license] is MIT, copyright **2026 Lauren Tan**. Marketplace descriptions were leads only, not accepted as source or license authority.

The single authoritative revision **`99743e9c151c8537cbbf1f98bb38f34ef3368453`**, dated **2026-10-15**, contains all three required texts. Raw GitHub blob bytes use LF. Converting LF to CRLF, with UTF-8 and no BOM and no other edit, reproduces **every exact registry hash**. This establishes content provenance including the Windows newline representation; it does not recover the original installer invocation. All three complete source texts were read during this investigation.

| Skill and pinned source path | Raw LF bytes / SHA-256 | Registry-matching CRLF bytes / SHA-256 |
|---|---|---|
| [principle-type-system-discipline][skill-type], `pstack/skills/principle-type-system-discipline/SKILL.md` | 1,557 / `5cdaf79785e3c12b2592b9469ee8c272143eb86ab7a18d8382197cea5fd30106` | 1,570 / `a8348a5e6f6b855a348032a0204f77db64bb61f04470f7fe26db972bad4ee1b7` |
| [principle-model-the-domain][skill-model], `pstack/skills/principle-model-the-domain/SKILL.md` | 1,858 / `52c0d85e0c3827c41c18299b642657d7b47eaf77b7b31609e42e0df42b84c75f` | 1,882 / `3cd35fc4269b87edb3067cfd80a41c72d8f878328a7d87de183f9a31f3453c98` |
| [principle-boundary-discipline][skill-boundary], `pstack/skills/principle-boundary-discipline/SKILL.md` | 1,883 / `62ac2862c2caa22dd14531f51c9c6bb445ceb198ca98a687e25b4d47c1f10a28` | 1,917 / `99c74b6676a4ca8e55f17f5db1264244b97b58c953d32bd305744a193a995305` |

The pinned [pstack/LICENSE][skills-license] has raw SHA-256 **`bc957ca6bee02792566a1a028d105e02e247c6e77cf057061674273da77b200e`**. Its complete copyright and permission notice must accompany restored copies. Each inspected skill directory contains only SKILL.md, with no helper scripts. The type skill names `typescript-best-practices` for TypeScript syntax and `principle-encode-lessons-in-structure` for a schema-related cross-reference; these mentions do not silently expand #26's three-skill requirement or establish that the referenced skills are installed. Preserve the original text/frontmatter, including `disable-model-invocation: true`; explicitly read the files for the mandated workflow.

**Restoration steps for the parent, not performed here:**

1. Fetch the three files and `pstack/LICENSE` from the full revision above, using GitHub content blobs or raw bytes. Verify the raw hashes first; never install current HEAD merely because its names match.
2. Decode as UTF-8, normalize existing CRLF to LF, then LF to CRLF. Encode UTF-8 without BOM. Verify the transformed hashes and sizes against the registry table before writing to the exact recorded skill directories. This is byte-preserving restoration of the recorded text, not a fabricated replacement.
3. If a destination now exists, compare it and preserve any differing installation instead of overwriting it. Keep the original license alongside each restored skill, or in a clearly associated retained source bundle; record repository, commit, source path, raw/restored hashes and newline transformation in the installation provenance.
4. Read the actual restored files in the next experiment session and verify their on-disk SHA-256 values. No `domain-modeling` equivalence claim or workflow waiver is necessary: the required originals are available. Installing a whole pstack plugin is unnecessary for these three files.

## Validation and remaining prerequisite work

The report's relative documentation link resolves locally and in the publication base. Primary-source links were fetched through HTTPS or the GitHub API; Codeberg raw/API endpoints and crates.io downloads were used when the web reader could not render their pages. The checked immutable skill blobs and license reproduce the hashes above. Report whitespace was checked independently of the existing uncommitted work.

All **seven** files in the [Telegram-Archive reference manifest](../../third_party/telegram-archive/manifest.json) matched their declared SHA-256 and byte size: LICENSE **35,149**; media_errors.py **1,962**; folder_utils.py **7,017**; transcription_contract.py **20,338**; message_utils.py **116,167**; test_atomic_download_helpers.py **4,177**; test_folder_utils.py **7,095**. Total **191,905 bytes**. They were not changed or executed; upstream tests are not TeleVault tests.

**Remaining to satisfy #26:** restore and read the exact three skills; install/locate the isolated official compiler and record actual versions; prove a native Windows link with the existing VS/SDK; resolve/fetch the selected actual-library graph and retain Cargo.lock, feature and license/source evidence; then link those results to #24. Research has removed the unknown skill-source blocker, but has not completed those operational prerequisites. #24's actual Session/DPAPI/checkpoint/public-auth-seam behavior and human verdict remain separate, unproven work.

**Next actionable step:** in the next prerequisite session, restore the three hash-verified skill files with their MIT notice, then provision the pinned isolated toolchain and run the native link smoke. Keep #26 **OPEN and claimed** until its completion evidence exists; do not edit the decision map based on this research.

## Primary-source references

[g-commit]: https://codeberg.org/Lonami/grammers/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86
[g-tree]: https://codeberg.org/api/v1/repos/Lonami/grammers/git/trees/e61cf8585e1e9969ab81eda9fb4725a1500e2d86?recursive=true
[g-root]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/Cargo.toml
[g-client]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-client/Cargo.toml
[g-session]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-session/Cargo.toml
[g-sender]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-mtsender/Cargo.toml
[g-crypto]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-crypto/Cargo.toml
[g-mtproto]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-mtproto/Cargo.toml
[g-build]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/grammers-tl-types/build.rs
[g-ignore]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/.gitignore
[g-package]: https://crates.io/api/v1/crates/grammers-client/0.12.0/download
[g-registry]: https://crates.io/api/v1/crates/grammers-client/0.12.0
[g-mit]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/LICENSE-MIT
[g-apache]: https://codeberg.org/Lonami/grammers/raw/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/LICENSE-APACHE
[edition]: https://doc.rust-lang.org/edition-guide/rust-2024/index.html
[aes]: https://crates.io/api/v1/crates/aes/0.9.4
[getrandom]: https://crates.io/api/v1/crates/getrandom/0.4.3
[tokio]: https://crates.io/api/v1/crates/tokio/1.54.1
[jiff]: https://crates.io/api/v1/crates/jiff/0.2.40
[flate-package]: https://crates.io/api/v1/crates/flate2/1.1.11/download
[random-package]: https://crates.io/api/v1/crates/getrandom/0.4.3/download
[libsql-package]: https://crates.io/api/v1/crates/libsql/0.10.0/download
[libsql-sys-package]: https://crates.io/api/v1/crates/libsql-sys/0.10.0/download
[libsql-build]: https://github.com/tursodatabase/libsql/blob/d8bc862d20bedc72945a1da27c8b7045414c0261/libsql-ffi/build.rs
[rust-release]: https://blog.rust-lang.org/2026/11/12/Rust-1.100.0/
[rust-dist]: https://static.rust-lang.org/dist/2026-11-12/channel-rust-1.100.0.toml
[rust-platform]: https://doc.rust-lang.org/rustc/platform-support.html
[rust-msvc]: https://doc.rust-lang.org/rustc/platform-support/windows-msvc.html
[rust-windows]: https://rust-lang.github.io/rustup/installation/windows.html
[rust-install]: https://rust-lang.github.io/rustup/installation/index.html
[rust-other]: https://rust-lang.github.io/rustup/installation/other.html
[rustup-release]: https://static.rust-lang.org/rustup/release-stable.toml
[rustup-checksum]: https://static.rust-lang.org/rustup/archive/1.29.3/x86_64-pc-windows-msvc/rustup-init.exe.sha256
[vs-env]: https://learn.microsoft.com/en-us/cpp/build/building-on-the-command-line?view=msvc-170
[dpapi]: https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata
[cargo-deps]: https://doc.rust-lang.org/cargo/reference/specifying-dependencies.html
[cargo-lock]: https://doc.rust-lang.org/cargo/guide/cargo-toml-vs-cargo-lock.html
[cargo-metadata]: https://doc.rust-lang.org/cargo/commands/cargo-metadata.html
[cargo-fetch]: https://doc.rust-lang.org/cargo/commands/cargo-fetch.html
[cargo-build]: https://doc.rust-lang.org/cargo/commands/cargo-build.html
[skills-readme]: https://github.com/cursor/plugins/blob/99743e9c151c8537cbbf1f98bb38f34ef3368453/pstack/README.md
[skills-license]: https://github.com/cursor/plugins/blob/99743e9c151c8537cbbf1f98bb38f34ef3368453/pstack/LICENSE
[skill-type]: https://github.com/cursor/plugins/blob/99743e9c151c8537cbbf1f98bb38f34ef3368453/pstack/skills/principle-type-system-discipline/SKILL.md
[skill-model]: https://github.com/cursor/plugins/blob/99743e9c151c8537cbbf1f98bb38f34ef3368453/pstack/skills/principle-model-the-domain/SKILL.md
[skill-boundary]: https://github.com/cursor/plugins/blob/99743e9c151c8537cbbf1f98bb38f34ef3368453/pstack/skills/principle-boundary-discipline/SKILL.md
