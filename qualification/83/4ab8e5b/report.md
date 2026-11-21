# TeleVault #83 / draft PR #97: Windows qualification

**PASS for the requested synthetic scope** on November 21, 2026. Candidate `4ab8e5b629889d4d20cfc658fccc4b5ba01fa5e4`. This is separate from the earlier #84 and `263d020` reader qualification.

## Bench and provenance

- OPERON-BENCH, Windows 11 Pro 25H2 build 26200.9974, native x64. WTS console session 1 was active and unlocked on `WinSta0\Default`, unelevated. The bundled Rust reference and restore destination were on NTFS. Isolated .NET SDK 11.0.100 win-x64 via `DOTNET_ROOT_X64`; the packaged process loaded its CoreCLR. Installed Microsoft Edge 157.0.4341.60.
- Each test invocation, packaged app launch, and guarded Edge group ran after verifying the bench, console, ZIPs and DLLs. Exact preflight timestamps are included.
- ProductVersion of app, all three Worker copies and both harness DLLs: `1.0.0+4ab8e5b629889d4d20cfc658fccc4b5ba01fa5e4`.

| Artifact | SHA-256 |
|---|---|
| `TeleVault-83-4ab8e5b-qualification.zip` | `8ad191e65ec0c94d253ae9b813dba0bc023d4a34166774e5f6f768884da0da56` |
| `TeleVault-win-x64-development.zip` | `a9025defa52db02ae71a18818fc72b38a224b7f1f60b122bf2ee9e61c37b20c6` |
| `TeleVault.Worker.dll` (packaged, VSTest, browser fixture) | `26182945f8f98e2b3eeec5eef34d35e1dd6bb833a56765e68c5c25cbbeee7056` |
| `TeleVault.Worker.Tests.dll` | `966a7e4dee06f06bf564ab509cc0d18f0676ab0d23a66b5553c65f8421d18d87` |
| `TeleVault.ReaderBrowserFixture.dll` | `50564b37fa6758401fc730c6f243ab09a9e52d5d05e33d8c8a785e8f9a329d75` |
| Bundled `reader.test.cjs` | `ebc4c2e11b372446d8276b274a0e46778fbda9a6e35a958fcf8b0edcee1ca6ad` |
| Bundled `package-lock.json` | `dfaa64549bae00bdf88300b9148b7168b288348f7dc9bd9cf138a6bfdcf6b08a` |

## Executed results

- **Bundled VSTest:** 69 passed, 0 failed, 0 skipped, using `TELEVAULT_RUST_REFERENCE_ARCHIVE` on NTFS. See the per-test CSV.
- **Unchanged fake-connector Edge contract:** after `npm.cmd ci --no-audit --no-fund`, `npm.cmd run test:browser:dotnet` ran one composite test and passed (0 failed/skipped). Installed Edge used a fresh Playwright context; no existing browser profile, tabs or accounts were used. The contract exercised registration, distinct login challenges, rejection and expiry, SMS resend, a pending 2FA challenge resumed in another authorized tab, overlapping chat identities, discovery and policy, live and backfill content, download, Lock tab and a new origin after restart. See `fake-edge-phases.csv` for the assertions and `fake-edge-result.txt` for Node's output. An initial PowerShell wrapper had a command-quoting error before npm or Edge launched; the wrapper was corrected. The shipped script, assets, lockfile and fixture binaries were unchanged. No harness diagnostic retry was needed.
- **Packaged Rust reader:** 16 passed. The verified executable restored to a fresh absent profile and archive destination, then natively dispatched and redeemed in disposable Edge. Pine and Cedar stayed isolated in timeline, media and search; Foreign was excluded. Deleted text was hidden until requested. Captured history returned keyboard focus to its opener. Appearance and capture status worked. Refresh/close required a fresh grant. Confirmed Stop closed the listener and disabled Open browser; Start plus Open browser reached the restored archive at a distinct local origin. See `packaged-reader-cases.jsonl`.
- **Download proof:** the Rust-reader `Save original` produced a browser download and an observed service-worker media request. Its 52 bytes matched the extracted original SHA-256 `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e`. The separate fake fixture asserted the synthetic download filename and PNG signature, not full-file equality.
- **Cleanup:** four guarded native shell dispatches. Original Windows HTTP/HTTPS commands restored; all five pre-existing Edge PIDs remained. The packaged disposable context observed zero non-loopback HTTP/HTTPS browser requests or tabs. Only the verified candidate PID was ended by the cleanup helper.

## Evidence boundaries

Five bench-inspected PNGs show only the synthetic reader content area or a subsection, not browser chrome or the desktop: timeline, captured history, verified original, Cedar search, and appearance. No screenshots of fake login fields were collected. Evidence excludes raw TRX, profile and archive directories, local paths, launch URLs and secret material. No real Telegram, existing browser profiles, elevation, reboot, sign-out, release, GitHub or repo writes. Live Telegram and browser/platform coverage beyond the supplied suites were not exercised.
