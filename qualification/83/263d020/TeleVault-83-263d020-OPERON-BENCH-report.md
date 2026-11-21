# TeleVault #83 / draft PR #97 — packaged synthetic reader qualification

**PASS for the tested packaged synthetic reader and native handoff.** Bundled VSTest: **69 passed, 0 failed, 0 skipped**. Final installed-Edge walkthrough: **16 passed, 0 failed**, including the verified original download.

## Bench and provenance

- November 21, 2026 UTC. `OPERON-BENCH`, Windows 11 Pro 25H2 build `26200.9974`, x64; active unlocked console session `1`, process/thread/input desktop `WinSta0\Default`, unelevated. The clean VSTest result was recorded around `11:51 UTC`; the final interactive restore through cleanup ran `12:02:33–12:02:59 UTC`.
- Candidate `263d02076790213fd57c5528f0d0cc82b5ecfa1a`; the supplied build provenance identifies #83 code `5595b2dc74a0c6071cc003fd5eb19a74d53b19ed` and the previously qualified #84 host. Verified ProductVersion `1.0.0+263d02076790213fd57c5528f0d0cc82b5ecfa1a` on `TeleVault.dll`, both Worker DLLs, and the Worker.Tests DLL.
- Outer `TeleVault-83-263d020-qualification.zip` SHA-256: `de87716de22aa24c975afb0b7d9cba6034bc7ce6f7ccacb9d89094f5643fab8c`. Inner `TeleVault-win-x64-development.zip` SHA-256: `c333fc1e3bc280ff6f77b321b08e3b801d6450fcf71826060b20c220a2232891`.
- Packaged and harness `TeleVault.Worker.dll` both matched `f6e447d9322fdec79bfa683b5edcfe9cb02c8370f452bb34e93ca3919cd6b623`. Harness `TeleVault.Worker.Tests.dll` matched `2f661801c4148e09087be47acb0f32af135f8b210778bae1e94430938032f533`.
- The bundled VSTest was invoked using provisioned SDK `11.0.100` x64 and `TELEVAULT_RUST_REFERENCE_ARCHIVE` pointing at the extracted Rust reference on NTFS. The packaged app loaded CoreCLR from the same SDK location selected via `DOTNET_ROOT_X64`. Host, session, build/arch, both ZIPs, DLL versions and pins were checked immediately before each invocation/app launch, guarded Edge dispatch, and each browser group. The included preflight log records those checks without local paths.
- The unchanged packaged executable restored the synthetic Rust archive with `--profile <fresh absent private profile> --restore-archive <extracted Rust archive> <fresh absent private archive destination>` (exit 0); the locator and the copied original were verified. The same profile was then launched normally. No reader rebuild or source edit was used.

## Observed in the shipped reader

| Area | Result |
| --- | --- |
| Native launch | The original candidate auto-started its loopback worker and dispatched installed Edge `157.0.4341.60`. The restored reader authorized the tab and removed the bootstrap fragment. The displayed Connected indicator is the local reader connection, not Telegram. |
| Timeline and history | The picker offered only Pine and Cedar. Pine showed its own Demo Group and the deletion marker; the deleted body was hidden by default, could be explicitly revealed, and could be hidden again. Keyboard-opened history showed `abc`, `abc123`, and `Unknown time`; Back to conversation returned focus to the history control. |
| Search and account isolation | Pine chat-scoped Pebble search did not return Cedar or Foreign. Cedar account search excluded Pine's `abc`, found only `Pebble from Cedar` for Pebble, opened the hit by keyboard, and returned zero matches for Foreign. Cedar's overlapping Demo Group did not show Pine's tombstone, retained text or original. |
| Media | Clicked **Save original** in Pine's Shared media panel. Playwright observed the shipped `media-worker.js` controller and its matching media request, then an actual Edge download. Local file length was 52 bytes; SHA-256 exactly matched the extracted Rust original: `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e`. No download bytes are included in this evidence. |
| Settings and status | Settings, Appearance, and Capture status navigated successfully. Dark theme applied and was restored to System. No account registration, authentication, or capture command was submitted. |
| Refresh, close, Stop and Start | Refresh and revisiting the closed tab's consumed navigation showed Archive locked. Each required a fresh native Open browser dispatch to authorize another tab. Confirmed Stop disabled browser launch and closed the old listener; Start plus Open browser opened the restored archive at a distinct origin with the old origin still down. Four guarded native dispatches were observed. |

## Isolation, limitations, and evidence

The unchanged app used the verified Windows shell route to an isolated installed Edge persistent context, created by Playwright from the supplied lockfile. A temporary per-user command was allowed only for the candidate's owned loopback origin and exact launch format, with an already-running disposable Edge profile. Both original HTTP and HTTPS commands were restored afterward; all five original Edge processes remained. No non-loopback HTTP/HTTPS page requests or tabs were observed in the disposable context. No actual Telegram interaction, existing user-browser tab/profile activity, reboot, sign-out, elevation, or GitHub change occurred.

Earlier smoke attempts had incomplete retained-content/search activation assertions. The recorded final run uses the specific tombstone control and a focused Cedar result; both completed successfully. Login challenges and other remaining browser gates reserved for the fake connector are **pending**, not claimed by this pass. This run does not establish live Telegram login or capture behavior.

The bundle contains the 69-row sanitized VSTest summary, the 16-case reader summary, preflights, native/restore observations and five bench-inspected PNGs: Pine timeline, captured history, Shared media, scoped Cedar search, and a Settings Appearance crop. Only synthetic reader content is visible. Browser chrome, launch grants, URL fragments and filesystem paths are excluded.
