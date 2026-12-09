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

Install the **.NET 11 Desktop Runtime** and **ASP.NET Core Runtime**, both Windows x64, at 11.0.0 or a compatible servicing patch. The Desktop Runtime includes the base .NET runtime. Use `dotnet --list-runtimes` to check the installed frameworks. The package carries Avalonia and its native rendering libraries.

Unzip the candidate and start `TeleVault.exe`. The Windows apphost reports the missing framework or installation before it loads TeleVault. If the runtimes are available only in an isolated SDK, set `DOTNET_ROOT_X64` to that SDK directory for the process you launch. A locally resolved SDK in `global.json` does not configure the runtime search for a standalone executable.

The package carries the pinned reader dependencies, TeleVault's license and redistribution notices for the desktop toolkit and its rendering, interop and platform dependencies, the archive and Telegram libraries, and diagnostic writers. [Reader lockfile](../../web/package-lock.json) · [TeleVault license](../../LICENSE) · [Third-party notices](../../THIRD_PARTY_NOTICES.md)

## Data directory and administrator access

The default Windows folder is `%LOCALAPPDATA%\TeleVault`. The only startup option is an absolute data directory. Start with a missing or empty directory, or reopen a TeleVault directory created with this layout.

```powershell
.\TeleVault.exe --data-dir 'D:\TeleVault'
```

The browser opened by the desktop lets you set the local administrator password. Save the eight recovery codes when shown and sign in. **Use a recovery code** sets a new password, invalidates existing tabs and replaces the entire code set. **Profile → Replace recovery codes** issues another set while signed in.

Sign-in opens the account dashboard. Use **Configuration → Telegram accounts** to authorize Telegram and **Configuration → Capture policy** to select chats. From the dashboard, choose **Open viewer** on an account and select a captured chat. Keep private Telegram steps in the [owner walkthrough](https://github.com/SapkaLabs/TeleVault/issues/40).

The Viewer build upgrades earlier TeleVault SQLite archives to record captured folder, formatting, and media metadata. An upgraded archive requires a build that supports the new schema. Use separate data directories to run older and newer builds side by side.

The directory holds `config.json`, `database\archive.sqlite3`, managed originals under `media\`, diagnostic files under `logs\` and Windows-user DPAPI-protected Telegram credentials under `secrets\`. Desktop Settings shows the active directory and saves the diagnostic level. One Windows user runs one resident desktop. A second launch reopens the resident instance.

To back up or relocate the data, exit TeleVault from the tray and copy or move the entire directory. Supply a non-default path every time you start the app. Ordinary folder permissions and disk encryption are under the owner's control. DPAPI material needs the same Windows user and protection keys. Earlier split-profile archives stay with the builds that created them.

## Configure the local address

The Viewer starts at `http://televault.localhost:50905`. MCP uses the same hostname and port at `/mcp`. In Desktop Settings, edit **Local hostname** and **Local port**, then select **Save address**. The next service start uses the saved address. You can also edit `viewerHost` and `viewerPort` in the data directory's `config.json` while TeleVault is stopped.

Use `localhost` or a name ending in `.localhost`, and a port from 1024 to 65535. If the port is occupied, choose another port in Desktop Settings or free the configured port.

## Install the Viewer in a browser

Start TeleVault once to initialize the archive. In Desktop Settings, choose **Set up browser installation**, then approve the TeleVault Viewer certificate for your Windows account. TeleVault restarts and opens HTTPS at the configured hostname and port. Sign in and use your browser's install action if supported. Repeat **Set up browser installation** when adopting a new hostname for HTTPS.

The installed Viewer reuses that address after the worker restarts. Start TeleVault before opening it. When the worker is unreachable, the installed Viewer shows an offline status page. Archive content and credentials stay out of its offline cache.

## Native chat export

Exit the desktop from its tray menu before opening the same archive with the maintenance tool. It needs the archive writer lock and asks for the local administrator password without echoing it. Use the account and chat IDs from the Viewer URL and an output filename that does not exist.

```powershell
.\tools\TeleVault.Export.exe export-chat --data-dir 'D:\TeleVault' --account 1 --chat 2 --format json --out 'D:\Exports\chat.json'
.\tools\TeleVault.Export.exe export-chat --data-dir 'D:\TeleVault' --account 1 --chat 2 --format html-zip --out 'D:\Exports\chat.zip' --from 2024-01-01 --through 2024-01-31 --zone UTC --media images,video
```

The export uses the same archive snapshot and limits as the Viewer. Dates are inclusive and default to no date filter. The native display time zone defaults to UTC. Run `TeleVault.Export.exe --help` for media options. An export becomes visible at the requested destination after generation and verification finish. If the process stops during publication, TeleVault removes the tracked temporary file the next time the archive opens with the destination folder available.
