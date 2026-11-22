# TeleVault #86 Windows reader acceptance, scenario 8

**Result: FAIL at 200% Edge zoom.** Keyboard activation still worked, but the focused Pine Demo Group row was vertically clipped at **679 × 318 CSS px**. The roster obscured the title and part of the focus outline. This recurred before opening the chat and after returning from Settings. The regular and 640 CSS px walkthroughs passed.

## Bench and pinned inputs

- OPERON-BENCH, Up Ethernet MAC `00-15-5D-E8-76-5A`, Windows 11 Pro 25H2 x64 build `26200.9974`. Windows confirmed active, unlocked RDP session 1 on `WinSta0\Default`, with T3 Code, Codex, and the automation in session 1.
- Installed stock Microsoft Edge `158.0.4370.33`. Windows window DPI was 96. Candidate used the existing x64 .NET SDK `11.0.100` with Core, Windows Desktop, and ASP.NET Core `11.0.0`. CoreCLR loaded from the verified test runtime. System x64 runtime inventory also showed all three `10.0.13` frameworks.
- Commit `bff393c82f305c14a7bd3d424975c0a6adaa4769`. Both DLLs reported ProductVersion `1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769`. Host, session, runtime, ZIP and extracted fingerprints were checked immediately before native launch.
- The fresh fixed NTFS profile and archive were owner-only. The exact candidate's offline restore exited 0. The restored SQLite integrity check passed. The full original Rust seed inventory, including SQLite, WAL, SHM, writer lock, and original media, matched the pinned baseline before and after the run.

| Input | SHA-256 |
| --- | --- |
| `TeleVault-85-bff393c-win-x64-development.zip` | `406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f` |
| `TeleVault.dll` | `ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e` |
| `TeleVault.Worker.dll` | `4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9` |
| `TeleVault.exe` | `9262eaa99430515dd1b67a012df92a9b09ba2c84a25869a85ec3463e98e7cac3` |
| `TeleVault-86-bff393c-parity-inputs.zip` | `4c39fc211fbaa506d4856e34df4276ab7cae4b0ab68947db5c9225970f5839fd` |
| 52-byte synthetic original, source and restored | `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e` |

## Keyboard observations

| Step | 1358 × 636 CSS px at 100% | 640 × 612 CSS px at 100% | 679 × 318 CSS px at 200% |
| --- | --- | --- | --- |
| Tab to Archive account. Use arrow keys to switch between Cedar and Pine and verify the roster. Tab to Pine Demo Group and press Enter. | PASS | PASS | **FAIL visual.** The picker worked and Enter opened Pine Demo Group. The focused row's title and part of its outline were clipped. |
| Open Search this chat. Type `Pebble`, submit, and press Enter on the Pine hit. Back to search results restored focus to the hit. Back to archive restored focus to Search this chat in Pine Demo Group. | PASS | PASS | PASS |
| Deleted message showed its placeholder with retained text hidden. Show and Hide worked by keyboard. Open Captured history, read `abc` and `abc123`, then Back to conversation. Focus returned to View captured history. | PASS | PASS | PASS with keyboard scrolling. Home then eight Down presses put both revisions on screen. A single Page Down did not show both together. |
| Open Media, reach the verified original link by Tab, and use Back to conversation. Focus returned to Media in Pine Demo Group. | PASS | PASS | PASS |
| Open Settings and use the visible Back to archive. | PASS. Pine Demo Group remained open. | PASS. Back to chats exposed Settings. Pine remained selected and its Demo Group reopened from the roster. | PASS for the route and retained account. The focused roster row showed the visual defect again. |
| Resize or zoom while Pine Demo Group is open. Verify identity and check layout. | PASS. Document width/scroll width 1358/1358. | PASS. Pine Demo Group stayed open. Document and reader width/scroll width 640/640. | PASS for context and measured horizontal fit. Document width/scroll width 679/679. Timeline width/scroll width 672/672, and keyboard Home/End moved scrollTop from 0 to 257 CSS px. History width/scroll width was 672/672. See the roster failure above. |

The stock Edge session was measured using read-only page geometry and device-pixel ratio with Windows DPI. Keyboard steps used native Tab, Enter, and arrow keys with UI Automation checking which control had focus. Screen crops verify the visible focus treatment. To reproduce the failure, use the maximized Edge window at 200% with a 679 × 318 CSS px page area. From Pine Demo Group, use Back to chats, then Tab to the Pine row. The clipped row still opens with Enter.

## Pending and cleanup

- **PASS** for the keyboard route into Discover chats and back. **UNEXERCISED** for connector-backed discovery. The synthetic restore rendered Find chats disabled. **UNEXERCISED** for disconnect confirmation and cancellation. The fixture supplied no Disconnect control in Settings. No connector refresh, sign-in, secret entry, or disconnect was attempted.
- **UNEXERCISED** for full preservation of existing Edge state. The candidate-owned loopback origin and new synthetic tab were verified, and only that tab was moved into a separate stock Edge window. The test restored its zoom to 100% and closed that window. All 12 pre-existing Edge window handles, the primary Edge process, and both HTTP(S) handlers matched the baseline. One of nine original Edge process identities was absent afterward, and the cause was unverified. Unrelated tabs were outside the inspection and input scope.
- T3 could create its own blank preview but could not attach it to the installed stock Edge tab. The run used the prior #86 stock Edge approach and native UI Automation. The exact commit's `docs/specs/windows-mvp-ui.md` was unavailable on the bench, so the walkthrough followed the scenario steps supplied with the task.
- The native diagnostics panel showed 0 write or settings errors and 0 dropped records. The isolated native launch trace contained seven INFO events, including browser opening and orderly shutdown. Browser console tracing was unexercised with the stock Edge method. Synthetic messages displayed Unknown time and Unknown sender where fixture metadata was absent.
- Native tray Exit returned 0. The candidate and its listener were gone and archive/profile locks were released. The restored logical SQLite SHA-256 remained `b1ed6f79195e23df4560270a446677f91c050780fbbb74e4137b9de83072244b`, the locator matched, and the original and full source inventory remained byte-identical. The run used synthetic data and involved no live Telegram, reboot, UAC, runtime or registry changes, or repository writes.

## Evidence

- `TV86-scenario8-100-keyboard.png` shows the account picker, named chat, search, result, and Settings Back focus.
- `TV86-scenario8-640-context.png` shows the placeholder, retained history, media, and Back controls at the narrow width.
- `TV86-scenario8-200-navigation.png` shows the clipped roster row, the visible result focus, the scrolled timeline, and Back routes.
- `TV86-scenario8-200-panels.png` shows both history revisions, the returned focus, and the media controls at 200%.
- `TV86-scenario8-SHA256SUMS.txt` covers this report and the four inspected PNGs. Crops exclude browser chrome, launch material, Windows paths and usernames, and unrelated desktop overlays.

