# TeleVault #86 / #41 Windows runtime prerequisites

**Result: both omission checks passed.** The framework-dependent TeleVault.exe apphost blocked managed startup and identified the missing x64 .NET 11.0.0 framework in each case.

## Candidate and bench

- Commit bff393c82f305c14a7bd3d424975c0a6adaa4769 and desktop DLL ProductVersion 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769.
- ZIP TeleVault-85-bff393c-win-x64-development.zip with SHA-256 406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f.
- Desktop TeleVault.dll SHA-256 ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e.
- The ZIP hash, extracted DLL hash, and ProductVersion were verified before every apphost invocation.
- OPERON-BENCH, Ethernet Up with MAC 00-15-5D-E8-76-5A, Windows 11 Pro 25H2 x64 build 26200.9974. The test process and T3 shared active unlocked RDP session 1 and the Default input desktop. The shell ran at medium integrity.
- No synthetic TeleVault owner was active at preparation or the prelaunch checks.

## Observations

| Omitted framework | Exact local dotnet --list-runtimes inventory | Expanded apphost dialog | Exit code |
| --- | --- | --- | --- |
| Microsoft.WindowsDesktop.App | Microsoft.NETCore.App 11.0.0 and Microsoft.AspNetCore.App 11.0.0 | Required: 'Microsoft.WindowsDesktop.App', version '11.0.0' (x64) | 0x80008096 (-2147450730) |
| Microsoft.AspNetCore.App | Microsoft.NETCore.App 11.0.0 and Microsoft.WindowsDesktop.App 11.0.0 | Required: 'Microsoft.AspNetCore.App', version '11.0.0' (x64) | 0x80008096 (-2147450730) |

- The WindowsDesktop capture run began at 2026-11-22 07:18:42 UTC. The ASP.NET Core capture run began at 2026-11-22 07:19:38 UTC.
- Both roots used x64 host files and selected frameworks copied from the existing per-user SDK 11.0.100 into fresh private local NTFS scratch. Each root's own dotnet executable returned the two listed runtimes before launch. Both DOTNET_ROOT_X64 and DOTNET_ROOT pointed to that root in the apphost process. The host's diagnostic output independently confirmed the isolated root and the missing framework.
- Each attempt used a unique, initially absent synthetic --profile path. File-system watchers recorded zero profile events, and the paths remained absent. Process and descendant monitoring observed zero IPv4 or IPv6 TCP listeners or UDP endpoints, zero child processes, and no CoreCLR load during the two capture runs. The monitor collected 27 and 29 endpoint samples respectively.
- Native UI Automation expanded See details. The window-only crops were checked visually for the app name, framework, version, architecture, and privacy. The dialogs were dismissed with WM_CLOSE. No download was selected.
- An initial WindowsDesktop attempt captured the collapsed apphost dialog. It exited with the same code, and monitoring recorded no profile writes or listeners. The WindowsDesktop attempt was repeated with a fresh synthetic profile to capture the expanded message.

The accompanying PNGs contain the apphost title and requirement text. SHA-256 checksums for this report and both PNGs are in the manifest.
