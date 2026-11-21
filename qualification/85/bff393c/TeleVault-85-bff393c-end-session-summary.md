# TeleVault #85 — real Windows end-session diagnostics

**PASS on OPERON-BENCH.** The exact development candidate (`bff393c82f305c14a7bd3d424975c0a6adaa4769`) reached live native Copying, handled cancellation during one normal Windows restart, and recovered offline to the same approved destination. This covers one Windows build and one synthetic fixture, not live Telegram.

## Candidate and restart

Every launch preflight verified MAC `00-15-5D-E8-76-5A`, Windows `26200.9974`, active unlocked console session 1, zero TeleVault residents, isolated SDK `11.0.100 win-x64`, and all three `11.0.0` runtimes (NETCore, WindowsDesktop and AspNetCore). The private and delivered ZIP pins, both DLL SHA-256 and ProductVersion pins, apphost pin, and the previously verified synthetic originals were rechecked. The final JSON contains the exact pins.

- Native **Moving archive** showed **Copying archive files…** with the original HWND disabled and zero candidate-owned TCP listeners. The same incomplete staged original grew from 5,898,240 to 20,840,448 bytes; the flushed marker captured 36,044,800 bytes. The final live gate observed 113,246,208 bytes, an unchanged locator, and an unpublished target.
- The sole normal `shutdown.exe /r /t 0` returned **0**. User32 1074 at 22:33:03.357Z was followed by session logoff and clean shutdown/start events, with no unexpected shutdown events. The new boot was 22:33:13.738Z (UTC, 2026-11-21); the old owner was absent. The locator still selected the source byte-for-byte, the destination was unpublished, and all 229,507,072 retained staged bytes matched the source prefix.
- The one exact-build launch recorded `MovePreparing → MoveCopying → EndSessionStarted → MoveInterrupted → EndSessionDrained` in order. The three Move records shared one operation ID. Interruption and drain both recorded `outcome=Canceled`; drain was logged at 22:33:03.557Z. No `ShutdownFailed` was recorded. Separate worker lifecycle records tie one service run to the launch and show it stopped before MovePreparing. The original mechanically preserved postboot result marks its stricter service-run field check false because these Move and desktop events omit that field; the exact-launch lifecycle correlation and cancellation fields are in `recovery-preflight.Drain` in the final JSON.

## Recovery

- The initial disposable restore clone omitted the empty `media/staging` directory and exited **1**, leaving no source archive. A fresh complete clone restored with exit **0** and empty streams. Committed SQLite integrity was `ok`, with zero foreign-key violations and no Telegram authorization/session rows.
- The postboot source original and markers matched. The private SQLite comparison found unchanged synthetic content and only `browser_notifications` housekeeping (22 to 2 rows); there were no SQLite sidecars. The offline retry to the exact approved destination exited **0**, published the archive, removed active staging through the supported command, and switched the locator without changing the archive identity.
- Source and destination committed SQLite SHA-256 matched before relaunch and after Exit: `4480a39e4080a7a84555cd8e6a6f46e61762a2c5e9cda2d2d809346d202dfc7d`. Both originals matched the pinned 2 GiB SHA-256 and passed all 4,096 chunk checks. The ordinary native relaunch selected the destination, showed **Archive worker running**, and had two loopback listeners. **Exit TeleVault** returned **0**; the final preflight found zero residents. The included bench-inspected crop shows only the worker status.

The final JSON supersedes the preliminary checkpoint sent during recovery. No live Telegram, unrelated apps or tabs, browser settings, or GitHub state were operated on.
