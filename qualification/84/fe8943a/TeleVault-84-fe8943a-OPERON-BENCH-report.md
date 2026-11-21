# TeleVault #84 / PR #95 — Windows native browser handoff

**PASS for #84 basic handoff and worker lifecycle.** Full browser reader parity is outside this result (#83 remains in progress).

## Provenance and environment

- Qualified November 21, 2026, 11:37:01–11:37:18 UTC on `OPERON-BENCH`, Windows 11 Pro 25H2, build `26200.9974`, x64. Console session `1` was WTS Active and unlocked; process, thread, and input desktop verified as `WinSta0\Default`, unelevated.
- Entry: `TeleVault-84-fe8943a-win-x64-development.zip` from Downloads. SHA-256: `8caa737ec5ecc05aee1ad85c6a1fe93bb02cf1e9b21adab952451f8556e40a2d`.
- Expected source: `fe8943a1d8389f443d9bdb074546514beb006647`. Extracted `TeleVault.dll` ProductVersion: `1.0.0+fe8943a1d8389f443d9bdb074546514beb006647`.
- Provisioned .NET SDK `11.0.100` (`win-x64`) selected through `DOTNET_ROOT_X64`; inspected the running candidate's loaded CoreCLR to confirm it came from that installation. Installed Edge `157.0.4341.60`.
- Rechecked host, OS build/architecture, unlocked console, ZIP digest, DLL ProductVersion, and SDK before both candidate launches and before each of the four Edge dispatches. The bundle includes the sanitized timestamped event log.

## Observed behavior

| Check | Result |
| --- | --- |
| Initial launch | Fresh synthetic TeleVault profile. The native window started the worker without a click; its loopback listener accepted connections. The app's actual Windows shell launch opened installed Edge in the disposable profile. The tab rendered the authorized Archive shell with `Lock tab` and `No accounts yet`. |
| Native **Open browser** | The button opened a second distinct tab that rendered the authorized shell at worker origin A. |
| Same-profile relaunch | After native caption Close hid the window, a second process (`9932`) exited `0`; the original PID `4500` and HWND `328720` were restored with the original worker and a third authorized tab. |
| Close-to-tray | Caption Close again hid that same window without ending the owner. The existing worker still served HTTP 200 with its required loopback host; the authorized browser tab remained interactive and opened local settings. No account was created. |
| Confirmed **Stop** | The native confirmation was accepted. The UI changed to `Archive worker stopped`, `Open browser` was disabled, no owned TCP listeners remained, and old origin A refused new connections. |
| Settings while stopped | Native Settings, the archive folder field, and the enabled `Change folder` control remained visible. No folder change was made. |
| Manual **Start**, then **Open browser** | Start established distinct loopback origin B, left origin A down, and re-enabled `Open browser` without dispatching a tab by itself. Pressing `Open browser` then opened a fourth independently authorized tab. The guarded shell observed exactly the dispatch sequence A, A, A, B. |

## Isolation and scope

The unmodified candidate used normal Windows shell dispatch. An otherwise absent, temporary per-user Edge command routed only a URL matching the candidate's loopback launch format and an exact-candidate-owned listening port. The route did not use or alter the existing Edge profile, account, or tabs; it used a new data directory and a dead loopback proxy for non-loopback requests. No external page was navigated and no actual Telegram activity, account setup, sign-out, reboot, or elevation occurred. The route was removed and HTTP/HTTPS resolved back to the original installed Edge command; the five pre-existing Edge processes remained. The synthetic candidate and browser no longer run. Cleanup of the test candidate used an exact-executable/PID fallback; graceful Exit is not claimed as part of this run.

The authorized shell showed `Reconnecting` and `Could not open your archive`. Those reader symptoms are recorded as observed and were **not** treated as a grant-redemption or native Stop failure. Archive reader endpoints, archive content, capture, downloads, and Telegram behavior were not qualified. The browser observation distinguishes the app's authorized view from its locked view; no grant, bearer, launch path or token was recorded in the evidence. Origin names are represented only as A and B.

## Window-only evidence

- `01-browser-authorized.png`: disposable Edge document viewport only, excluding the toolbar/address surface. The authorized shell and the #83 reader symptoms are both visible.
- `03-stop-confirmation.png`: candidate Stop modal only.
- `04-native-stopped-settings.png`: candidate window only; local synthetic profile path redacted. The stopped status, disabled `Open browser`, and accessible Settings remain visible.
