# TeleVault desktop host qualification

Ticket [#79](https://github.com/SapkaLabs/TeleVault/issues/79) passed the desktop host and apphost prerequisite checks on OPERON-BENCH.

- Source commit `dd75e1f2ee7f83f162b6f466ae4ee4df9b4d614c`. The candidate DLL's informational version identified this commit.
- ZIP SHA-256 `40a11dcc855665e3231017354d94b916617254bdcaddf01b089fb25cbfcb915c`.
- Windows 11 Pro 25H2 x64 build 26200.9711. Session 1 was active and unlocked before every run. The ZIP digest matched before every launch.
- The isolated SDK 11.0.100 supplied `Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App`, and `Microsoft.AspNetCore.App`, all 11.0.0. The machine-wide 10.0.13 runtimes remained untouched.

| Scenario | Observed result | Inspected capture |
| --- | --- | --- |
| Initial launch | The app started the worker and presented Stop without input. | [Running](running.png) |
| Same-process stop and restart | Stop → Start → Stop changed the button and status in the same window and process. Normal close returned exit code 0. | [Stopped](stopped.png) |
| Missing Windows Desktop runtime | Apphost identified the x64 `Microsoft.WindowsDesktop.App` 11.0.0 prerequisite. Dismissal returned `0x80008096`. | [Missing Desktop](missing-desktop.png) |
| Missing ASP.NET Core runtime | Apphost identified the x64 `Microsoft.AspNetCore.App` 11.0.0 prerequisite. Dismissal returned `0x80008096`. | [Missing ASP.NET Core](missing-aspnetcore.png) |

Two headless tests passed from the same source commit. One exercised serialized start, drain, and restart. The other verified that a failed drain disposes the run and prevents restart. Framework-dependent publish contained the TeleVault apphost, assemblies, browser reader assets and notices. The ZIP had no bundled .NET runtime.

The bench used native Windows UI Automation and window-only captures because Computer Use could not import `@oai/sky`. The bench installed the exact SDK from Microsoft's binary ZIP and verified the publisher's SHA-512 after PowerShell blocked the installer script. The bench inspected all four crops. The test used synthetic state and did not exercise account, archive, or browser behavior.
