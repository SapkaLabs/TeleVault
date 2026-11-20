# .NET 11 development build

The Windows x64 development host starts one worker run in a WinForms window. Stop drains and disposes the Generic Host. Start creates a fresh run in the same window. The host packages the existing reader files for the ASP.NET Core port in [#83](https://github.com/SapkaLabs/TeleVault/issues/83). At this stage, startup does not open an archive or connect to Telegram.

## Build and verify

Use PowerShell 7, Git, Node.js with npm and the Windows x64 .NET SDK 11.0.100. The solution pins that SDK and prefers the checkout-local `.dotnet` installation when present. See the [.NET 11 download page](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) for the SDK and runtimes.

From the repository root:

```powershell
npm --prefix web ci
npm --prefix web run build
dotnet build TeleVault.slnx -c Release
dotnet test dotnet/TeleVault.Worker.Tests/TeleVault.Worker.Tests.csproj -c Release
./scripts/windows/build-dotnet-development.ps1 -OutputDirectory ./scratch/dotnet-development
```

The publish script creates a fresh output directory containing the application, a Windows x64 development ZIP and its SHA-256 checksum. The archive order and timestamps are fixed for reproducible comparisons. For qualification, record the source commit, the actual ZIP digest, and the installed shared frameworks on the test machine.

## Run

Install the Windows x64 .NET Desktop Runtime and ASP.NET Core Runtime. For this build both are required at 11.0.0 or a compatible servicing patch. The desktop runtime also supplies the base .NET runtime. Use `dotnet --list-runtimes` to check for `Microsoft.WindowsDesktop.App`, `Microsoft.AspNetCore.App` and `Microsoft.NETCore.App`.

Unzip the candidate and start `TeleVault.exe`. The Windows apphost reports the missing framework or installation before it loads TeleVault. If the runtimes are available only in an isolated SDK, set `DOTNET_ROOT_X64` to that SDK directory for the process you launch. A locally resolved SDK in `global.json` does not configure the runtime search for a standalone executable.

The application uses the Windows Forms and ASP.NET Core shared frameworks. No runtime binaries are bundled. The reader bundle uses the pinned npm dependencies in [web/package-lock.json](../../web/package-lock.json). The output carries the MIT notices for React, React DOM and Zod along with TeleVault's [license](../../LICENSE). MSTest and the test adapter are development dependencies and are excluded from desktop publish.
