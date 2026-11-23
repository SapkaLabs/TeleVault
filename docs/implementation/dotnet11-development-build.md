# .NET 11 development build

The Windows x64 development host starts one worker run in an Avalonia control window. Stop drains and disposes the Generic Host. Start creates a fresh run in the same window. The worker opens the selected archive on startup. The application opens the default browser and asks you to enter the tab's approval code in the desktop window.

## Build and verify

Use PowerShell 7, Git, Node.js with npm and the Windows x64 .NET SDK 11.0.100. The solution pins that SDK and prefers the checkout-local `.dotnet` installation when present. See the [.NET 11 download page](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) for the SDK and runtimes.

From the repository root:

```powershell
npm --prefix web ci
npm --prefix web run build
dotnet build TeleVault.slnx -c Release
dotnet test TeleVault.slnx -c Release --no-build
./scripts/windows/build-dotnet-development.ps1 -OutputDirectory ./scratch/dotnet-development
```

The publish script creates a fresh output directory containing the application, a Windows x64 development ZIP and its SHA-256 checksum. The archive order and timestamps are fixed for reproducible comparisons. For qualification, record the source commit, the actual ZIP digest, and the installed shared frameworks on the test machine.

The platform-neutral solution runs on Linux with the pinned SDK. The platform projects treat
CA1416 as an error. The [Linux workflow](../../.github/workflows/dotnet-platform-neutral.yml)
runs these two commands.

```sh
dotnet build TeleVault.PlatformNeutral.slnx -c Release
dotnet test TeleVault.PlatformNeutral.slnx -c Release --no-build
```

## Run

Install the Windows x64 ASP.NET Core Runtime and base .NET runtime at 11.0.0 or a compatible servicing patch. Use `dotnet --list-runtimes` to check for `Microsoft.AspNetCore.App` and `Microsoft.NETCore.App`. The package carries Avalonia and its native rendering libraries.

Unzip the candidate and start `TeleVault.exe`. The Windows apphost reports the missing framework or installation before it loads TeleVault. If the runtimes are available only in an isolated SDK, set `DOTNET_ROOT_X64` to that SDK directory for the process you launch. A locally resolved SDK in `global.json` does not configure the runtime search for a standalone executable.

The package carries the pinned reader dependencies, TeleVault's license and redistribution notices for the desktop toolkit and its rendering, interop and platform dependencies, the archive and Telegram libraries, and diagnostic writers. [Reader lockfile](../../web/package-lock.json) · [TeleVault license](../../LICENSE) · [Third-party notices](../../THIRD_PARTY_NOTICES.md)

## Archive selection and recovery

The .NET build stores its archive selection in the private `%LOCALAPPDATA%\TeleVault.NET.Archive1` profile. First launch creates an archive in the new EF Core SQLite format. Keep earlier archives with the versions that created them. Restore accepts a verified copy of the new format and requires fresh Telegram authorization before capture. [Fresh archive decision](../adr/0011-fresh-overhaul-archive.md)

```powershell
.\TeleVault.exe --restore-archive 'C:\Private Backup\TeleVault' 'C:\Recovered TeleVault'
.\TeleVault.exe
```

On a fresh .NET profile, set a new archive location with `--archive-folder <path>` before the first launch. Choose **Exit TeleVault** from the tray before using `--copy-archive <path>` to make a verified backup or `--move-archive <path>` to select a verified copy. All destinations require an existing local NTFS parent. For synthetic runs, put `--profile <absolute-path>` before the archive operation to use a disposable profile. Each Windows user can run one TeleVault instance at a time across all profile paths.

With TeleVault stopped, run `TeleVault.exe --rebuild-projections <workspace> <account>` to rebuild the selected account's conversation and search views from retained history. The local owner workspace ID is `1`. Use the Telegram account ID shown by the reader for the target account.
