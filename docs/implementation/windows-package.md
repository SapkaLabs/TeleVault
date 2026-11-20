# Build and verify the Windows executable folder

TeleVault ships as an x64 Windows ZIP. It contains the executable, its launch instructions, the exact source and dependency manifest, and the included licenses. The browser reader and SQLite are embedded in the executable. The MSVC C runtime is statically linked and the package checks the Windows system DLL imports before writing the ZIP.

## Build tooling

Run the recipe from a checkout of the commit being qualified. It exports that commit to a temporary directory, installs from the npm lockfile, and builds the locked Rust release. The package uses Rust and Cargo 1.100.0 for `x86_64-pc-windows-msvc`, Node 24.12.0, npm 11.6.2, MSVC 14.51.36231 and Windows SDK 10.0.26100.0. Use PowerShell 7.4 or later. The manifest records its exact version along with the compiler and linker file versions. [The Cargo build artifact format](https://doc.rust-lang.org/cargo/reference/external-tools.html#json-messages) · [The esbuild metafile](https://esbuild.github.io/api/#metafile)

```powershell
$first = Join-Path $env:TEMP 'TeleVault-candidate-a'
$second = Join-Path $env:TEMP 'TeleVault-candidate-b'
pwsh -NoProfile -File scripts/windows/build-package.ps1 -OutputDirectory $first
pwsh -NoProfile -File scripts/windows/build-package.ps1 -OutputDirectory $second

$a = Get-ChildItem -LiteralPath $first -Filter '*.zip' -File
$b = Get-ChildItem -LiteralPath $second -Filter '*.zip' -File
$sha = (Get-FileHash -LiteralPath $a.FullName -Algorithm SHA256).Hash
if ($sha -ne (Get-FileHash -LiteralPath $b.FullName -Algorithm SHA256).Hash) {
    throw 'The two package builds differ.'
}
```

Use `-Offline` for a repeat build with warm dependency caches. Each build uses a fresh source and output tree. The ZIP writes file paths in ordinal order with a fixed timestamp, and its SHA-256 is written next to it. The packaged `manifest.json` lists the source commit, lockfile digests, exact built Rust crate units and features, embedded npm inputs, SQLite source version and digest, and executable hash and native imports. The [upstream notices](../../THIRD_PARTY_NOTICES.md) explain the provenance of the shipped code.

## Clean Windows launch

The automated clean-host check uses the Windows Sandbox CLI and a disposable Windows user profile. It disables networking and sets Edge's first-run policy inside the guest so the browser opens the archive directly. It records the default browser and profile, CPU, OS build and filesystem. The check verifies the ZIP and executable checksums in the guest, opens TeleVault in the Windows default browser, opens **SQLite runtime** in **Settings**, then locks and reopens the reader through the same backend. [Windows Sandbox CLI](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-cli) · [Microsoft Edge first-run policy](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-browser-policies/hidefirstrunexperience)

```powershell
pwsh -NoProfile -File scripts/windows/test-clean-launch.ps1 -Package $a.FullName `
    -ExpectedSha256 $sha -EvidencePath (Join-Path $first 'clean-launch.json')
```

SQLite diagnostics read the live archive connection and exercise a query against the FTS5 index. The clean-host report identifies the actual SQLite version, WAL mode, synchronous FULL, foreign-key enforcement and loaded FTS5 support. The report records compile options and launch outcomes without the archive path, browser URLs, or credentials.

The candidate digest and clean-launch evidence belong to the exact tested commit. The staged archive walkthrough, browser protocol gates, storage recovery, and live Telegram interoperability remain later W3 checks.
