# TeleVault #83 / draft PR #97: final media contract

**PASS for the requested synthetic Windows qualification.** Run November 21, 2026 on OPERON-BENCH; separate from the `263d020` and `4ab8e5b` runs.

## Provenance and bench

- Candidate `251b8ea3d96247e9c49d0185da2d1091b0a71b7e`; all checked assemblies reported ProductVersion `1.0.0+251b8ea3d96247e9c49d0185da2d1091b0a71b7e`.
- Windows 11 Pro 25H2 build 26200.9974 native x64. Console session 1 was WTS Active and unlocked on `WinSta0\Default`; unelevated. Isolated SDK 11.0.100 win-x64 via `DOTNET_ROOT_X64`; installed Microsoft Edge 157.0.4341.60. The restored archive and VSTest Rust fixture were on local NTFS.
- Verified the host, console, SDK, both archive hashes and assembly pins before each test invocation, app launch and guarded browser group. Timestamped results are in `preflights.txt`.

| Artifact | Verified SHA-256 |
|---|---|
| `TeleVault-83-251b8ea-qualification.zip` | `5d6fe094e491f6fdd3b9661fb8ed5f3243ce4cf9c0b0fdb706cb644d21977e18` |
| `TeleVault-win-x64-development.zip` | `d124978ce14460bed0e64eb464464cd278d1324872c8c97ec47e97dd18a5bb94` |
| `TeleVault.Worker.dll` (identical app, VSTest and fixture copies) | `2d2b11f909f9edd911473ed2e5b8eb1d903dc1f36329b26ee73dfbe6ea562bdb` |
| `TeleVault.Worker.Tests.dll` | `7077696795b645a6afd54db160a179facf72bd16cc3f717a208b0f9912e16f8d` |
| `TeleVault.ReaderBrowserFixture.dll` | `ee3c68558395341eb8316659e8ab2ed30db316618f9110fad50bb3c16d47e505` |
| Shipped `reader.test.cjs` | `9a16e39380462617bb7a29c277c3e4062e459c9dde76877bed6ccfc9c396556e` |
| Shipped `package-lock.json` | `dfaa64549bae00bdf88300b9148b7168b288348f7dc9bd9cf138a6bfdcf6b08a` |

## Results

- **VSTest: 69 passed, 0 failed, 0 skipped.** `TELEVAULT_RUST_REFERENCE_ARCHIVE` pointed to the bundled fixture on NTFS. `ReaderWireContractKeepsOverlappingAccountHistorySearchAndOriginalsScoped` passed: the six-byte `bytes=524286-524291` range crosses the committed 512 KiB boundary at offset 524288, returns HTTP 206, and matches the expected bytes. The bundled DLL's assertions were confirmed by local metadata inspection. The range assertion was in VSTest, not the Edge PNG test.
- **Unchanged isolated Edge contract: 1 composite test passed, 0 failed/skipped.** Ran `npm.cmd ci --no-audit --no-fund` then `npm.cmd run test:browser:dotnet`, using the bundled fake connector and actual packaged reader assets. The synthetic PNG preview successfully decoded (natural width 1). Save original reported `Synthetic.png`; the full downloaded bytes matched SHA-256 `a3ddde277d24c767cf92bc0c94b6af6a36652e760d3096aea896f111b356aafa`. Registration, independent login/2FA/resend, discovery, capture, Lock tab and the new service origin also passed. No harness changes or retries.
- **Guarded packaged Rust reader: 16 passed, 0 failed.** Restored the bundled archive to fresh absent synthetic profile/archive destinations. The unmodified app natively opened authorized Edge. Pine/Cedar and Foreign exclusion, retained-history controls, keyboard focus, settings, reload/close grant renewal and Stop/Start passed. The service worker made the media request and the 52-byte Save original matched its extracted Rust source SHA-256 `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e`.
- **Isolation and cleanup:** four guarded native dispatches; no non-loopback HTTP(S) request or tab in the packaged test context. Original Windows HTTP and HTTPS browser commands were restored, with all five pre-existing Edge PIDs remaining. No real Telegram, external accounts, elevation, sign-out, reboot, source edits or GitHub writes.

The included bench-inspected screenshots show only synthetic packaged-reader content: Pine timeline, verified original panel, and Cedar search. They are not screenshots of the separate fake PNG contract. Raw browser profiles, local paths, launch URLs and credential material are excluded. Live Telegram was not tested.
