# .NET 11 development build

The Windows x64 development host starts one worker run in an Avalonia control window. Stop drains and disposes the Generic Host. Start creates a fresh run in the same window. The worker opens the selected archive on startup. The application opens the default browser for administrator setup on first launch and sign-in on later launches.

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

## Data directory and administrator access

The default Windows folder is `%LOCALAPPDATA%\TeleVault`. The only startup option is an absolute data directory. Start with a missing or empty directory, or reopen a TeleVault directory created with this layout.

```powershell
.\TeleVault.exe --data-dir 'D:\TeleVault'
```

The browser opened by the desktop lets you set the local administrator password. Save the eight recovery codes when shown and sign in. **Use a recovery code** sets a new password, invalidates existing tabs and replaces the entire code set. **Profile → Replace recovery codes** issues another set while signed in. Telegram account authorization follows separately in Settings.

The directory holds `config.json`, `database\archive.sqlite3`, managed originals under `media\`, diagnostic files under `logs\` and Windows-user DPAPI-protected Telegram credentials under `secrets\`. Desktop Settings shows the active directory and saves the diagnostic level. One Windows user runs one resident desktop. A second launch reopens the resident instance.

To back up or relocate the data, exit TeleVault from the tray and copy or move the entire directory. Supply a non-default path every time you start the app. Ordinary folder permissions and disk encryption are under the owner's control. DPAPI material needs the same Windows user and protection keys. Earlier split-profile archives stay with the builds that created them.
