# TeleVault #80 / draft PR #93: Windows bench qualification

**Result: ordinary-session qualification passed. Native disk-full and detached-volume checks remain pending.** All runs used the exact candidate from source `7de4f3f3d516f05adb61125a8d882bc62fd5cde3` on OPERON-BENCH, Windows 11 25H2 build `26200.9711`, on November 20–21, 2026 (UTC+02:00). Session 1 was WTSActive with unlocked `WinSta0 Default` input desktop, and the process was not elevated. Host, build, desktop, ZIP digest and extracted identity were rechecked before each candidate launch and harness run. All profiles, archives and fault injections were synthetic and disposable on local NTFS. No live Telegram, existing profiles, original installations, credentials, or GitHub writes were used.

## Verified inputs

| Item | Verified SHA-256 |
|---|---|
| Qualification bundle from Downloads | `ad210bca0cbabcf05d4f52f075870a469b7158340b263c11c672ab3540ed5e6f` |
| `TeleVault-win-x64-development.zip` | `85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef` |
| `TeleVault.dll` | `10544fe8d41f76ae133acee4e871e2bac26884b50746f43ec7fdf5c7085b18c3` |
| Published and harness `TeleVault.Worker.dll` (identical) | `b799356013d0d05f6637d49e04debb20a264a9ed8fb3cd59acf775b81a0bee5e` |
| Bundled `TeleVault.Worker.Tests.dll` | `58f83852e0add538c9db41df5669c4aa05760e81496bbec6ebbdff99d1e61d1f` |

Both app and test assembly reported ProductVersion `1.0.0+7de4f3f3d516f05adb61125a8d882bc62fd5cde3`. The isolated x64 SDK resolved to `11.0.100`, with both `DOTNET_ROOT_X64` and `DOTNET_ROOT` set. The bundled fixture was freshly extracted with its empty `media/staging` directory preserved. The inbound ZIP was already present; no Taildrop receive was run.

## Outcomes

| Scenario | Result and exit codes |
|---|---|
| Bundled VSTest with `TELEVAULT_RUST_REFERENCE_ARCHIVE` | **PASS** (exit 0): 29 passed, 0 failed, 1 skipped (`NativeDiskFullKeepsCommittedStagingAndCanRetry`, inconclusive because the native pressure workspace was not attached). |
| Two profiles / one store identity | **PASS in both orders.** Two independent CLI restores (exit 0 each) had separate locator paths and the same Rust store identity. While A owned the identity, a separate B process displayed **Archive worker could not start**, while A still displayed **Archive worker running**, with Stop and a WAL at A's selected copy. B's entire archive and locator remained byte-identical, and there was no fallback. After A exited, B launched and ran on its own selected copy. A then got the same refusal while B owned the identity and ran after B exited. All five application closes were graceful (exit 0); no process was forcibly stopped. This proves cross-process exclusion and release on owner exit in the tested Windows session, not cross-session behavior. |
| Fresh startup and close | **PASS.** The running worker created one database under its explicit fresh profile. Graceful close exit 0, WAL closed. |
| Rust restore and original | **PASS** (restore exit 0). Store/media markers and the 52-byte original matched the Rust inputs. Every Rust source file remained byte-identical through all runs. All five isolated read-only SQLite snapshots passed `integrity_check` with zero foreign-key violations. Restores differ from Rust in five tables, and independent restores differ from each other in `browser_streams`; each contender was compared with its own post-restore baseline. Persistent bytes of each copy remained unchanged by UI testing. |
| Selected folder moved away and returned | **PASS.** Visible refusal while missing, with no fallback, recreation or locator change; returned copy ran in the same profile and kept its persistent bytes. Both closes exit 0. |
| Executable-folder replacement | **PASS.** Renamed the stopped disposable executable directory, re-extracted the verified ZIP into the original path and reopened the same synthetic profile. Worker ran on the same selected copy; locator and persistent archive bytes unchanged. Graceful close exit 0. |
| Publication-to-selection interruption and retry | **PASS.** A synthetic script held the old locator with read-only sharing, preventing replacement. CLI restore exited 1 after publishing the verified destination; prior selection and prior archive bytes stayed intact. Releasing the handle and retrying exited 0, reused the published bytes, selected that archive, and ran the UI worker there (graceful close exit 0). |
| Native disk-full / detached volume | **PENDING.** Ordinary medium-integrity token, Administrators SID deny-only; no confirmed approved elevated bench console available. Staged VHD file matched SHA-256 `da70bb467b5178e8f3b19b786cf545ee257b8e38e882e3ef0afda83a52dc74fc`. No UAC prompt, privilege change, attach, detach, capacity/label/marker validation, or native pressure test performed. The folder-rename regression does not substitute for native detach. |

The local Computer Use and setup-local-sdk skill documents were consulted. The Computer Use `node_repl` tool was not exposed and the `@oai/sky` import failed with `ERR_MODULE_NOT_FOUND`. Native Windows UI Automation and PID-verified `PrintWindow` were used instead. The outcomes log retains two discarded identity setup attempts: the test script initially required byte-identical SQLite files across independent restores, then initially failed to recognize the application's actual generic startup-refusal text. Neither assumption was a candidate acceptance criterion; the full rerun passed on fresh separate profiles and copies. No TeleVault process remained after testing.

## Evidence

Nine window-only PNGs were inspected on OPERON-BENCH by visual review of both unique images and SHA-256 equality for the pixel-identical captures. Status and button are legible; the images contain no desktop, paths, account identifiers, messages, or credentials. Identical images were independently captured at the named checkpoints.

| PNG names (prefix `TeleVault-80-7de4f3f-`) | SHA-256 |
|---|---|
| `identity-A-while-B-refusal.png`, `identity-B-while-A-refusal.png`, `selected-folder-missing.png` | `ad356bb8e22f061155a29219c29ab90c300c3b28ebc76fc8b76226c373e176eb` |
| `fresh-startup.png`, `identity-A-recovery.png`, `identity-B-recovery.png`, `replacement-running.png`, `selected-folder-returned.png`, `selection-retry-running.png` | `135957d4024a047a4fbbcb42cdbb8937e53b21bb2eb3e77b0bcd07d9b287ac31` |

The companion preflight, outcomes and storage-hash records hold sanitized checkpoint details, exit codes and fixture/destination hashes. The SHA-256 manifest covers the report, these records and all nine captures.
